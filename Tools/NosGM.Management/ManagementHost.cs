using System.Globalization;
using System.Net;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using NosGm.DAL.Management;
using NosGm.Data.Management;
using NosGm.Domain;

namespace NosGM.Management;

internal sealed record LoginRequest(string AccountId, string Key);

internal static class ManagementHost
{
    internal const string CookieName = "__Host-nosgm-management";
    private const string SessionItem = "NosGM.Management.Session";

    internal static WebApplication Build(int port, X509Certificate2 certificate, StaffKeyRegistry keys,
        ManagementSessions sessions, Func<IManagementActorContext, ManagementReadService> serviceFactory, SessionJournal journal)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = [],
            EnvironmentName = Environments.Production,
            ApplicationName = typeof(ManagementHost).Assembly.FullName,
            ContentRootPath = AppContext.BaseDirectory
        });
        // Do not permit appsettings/ASPNETCORE_URLS/Kestrel endpoint overrides.
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 4096;
            options.Limits.MaxRequestHeadersTotalSize = 16384;
            options.Limits.MaxConcurrentConnections = 64;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            options.Listen(IPAddress.Loopback, port, listener => listener.UseHttps(certificate));
        });
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
            // Preserve Int64 account/character IDs exactly in JavaScript, even above 2^53.
            options.SerializerOptions.NumberHandling = JsonNumberHandling.WriteAsString;
            options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        });
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddFixedWindowLimiter("login", limiter =>
            {
                limiter.PermitLimit = 10;
                limiter.Window = TimeSpan.FromMinutes(1);
                limiter.QueueLimit = 0;
                limiter.AutoReplenishment = true;
            });
            options.AddPolicy("api", context =>
            {
                var session = Current(context);
                string partition = session == null ? "unauthenticated" :
                    session.AccountId.ToString(CultureInfo.InvariantCulture);
                return RateLimitPartition.GetFixedWindowLimiter(partition, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = session == null ? 30 : 120,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true
                });
            });
        });

        var app = builder.Build();
        app.UseRouting();
        app.Use(async (context, next) =>
        {
            var response = context.Response;
            response.Headers.CacheControl = "no-store";
            response.Headers.Pragma = "no-cache";
            response.Headers.XContentTypeOptions = "nosniff";
            response.Headers.XFrameOptions = "DENY";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
            response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
            response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
            response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";

            // Explicit loopback, TLS and exact authority validation; never trust forwarded headers.
            var request = context.Request;
            string origin = "https://127.0.0.1:" + context.Connection.LocalPort.ToString(CultureInfo.InvariantCulture);
            if (!request.IsHttps || context.Connection.RemoteIpAddress == null ||
                !IPAddress.IsLoopback(context.Connection.RemoteIpAddress) ||
                !string.Equals(request.Host.Host, "127.0.0.1", StringComparison.Ordinal) ||
                request.Host.Port != context.Connection.LocalPort)
            {
                response.StatusCode = 403;
                return;
            }
            var suppliedOrigin = request.Headers.Origin;
            if ((suppliedOrigin.Count != 0 && (suppliedOrigin.Count != 1 || suppliedOrigin[0] != origin)) ||
                (HttpMethods.IsPost(request.Method) &&
                    (suppliedOrigin.Count != 1 || request.Headers["X-NosGM-Request"] != "management")) ||
                request.Headers["Sec-Fetch-Site"].Any(v => v == "cross-site"))
            {
                response.StatusCode = 403;
                return;
            }

            if (request.Cookies.TryGetValue(CookieName, out string token))
                context.Items[SessionItem] = sessions.Resolve(token);

            try { await next(context); }
            catch (Exception)
            {
                // Never disclose database exceptions, raw requests, credentials, or partial results.
                if (!response.HasStarted) response.StatusCode = 503;
                else context.Abort();
            }
        });
        app.UseRateLimiter();

        app.MapGet("/", () => Asset("Management.Index", "text/html; charset=utf-8"));
        app.MapGet("/console.css", () => Asset("Management.Style", "text/css; charset=utf-8"));
        app.MapGet("/console.js", () => Asset("Management.Script", "text/javascript; charset=utf-8"));

        app.MapPost("/api/session/login", async (HttpContext context) =>
        {
            if (!context.Request.HasJsonContentType()) return Failure(400, "InvalidRequest");
            LoginRequest request;
            try { request = await context.Request.ReadFromJsonAsync<LoginRequest>(context.RequestAborted); }
            catch (JsonException) { return Failure(400, "InvalidRequest"); }
            catch (BadHttpRequestException) { return Failure(400, "InvalidRequest"); }

            if (request == null || !keys.Verify(request.AccountId, request.Key, out long actorId))
            {
                journal.Record(SessionEvent.InvalidCredential);
                return Failure(401, "Unauthorized");
            }
            // A provisioned credential is necessary but insufficient. This uses the same
            // pre/post persisted checks and mandatory audit as every management read.
            var eligibility = serviceFactory(new RequestActor(actorId)).CheckSessionEligibility();
            if (eligibility.Status != ManagementReadStatus.Ok)
            {
                journal.Record(eligibility.Status == ManagementReadStatus.Unavailable ? SessionEvent.Unavailable : SessionEvent.Denied, actorId);
                return eligibility.Status == ManagementReadStatus.Unavailable
                    ? Failure(503, "Unavailable") : Failure(401, "Unauthorized");
            }
            sessions.Revoke(Current(context));
            var created = sessions.Create(actorId);
            if (created.Session == null) return Failure(503, "Unavailable");
            if (!journal.Record(SessionEvent.Issued, actorId))
            {
                sessions.Revoke(created.Session);
                return Failure(503, "Unavailable");
            }
            context.Response.Cookies.Append(CookieName, created.Token, CookieOptionsFor(created.Session.ExpiresAt));
            return Results.Json(new { accountId = created.Session.AccountId, expiresAt = created.Session.ExpiresAt });
        }).RequireRateLimiting("login");

        app.MapGet("/api/session", (HttpContext context) =>
        {
            var session = Current(context);
            return sessions.IsCurrent(session) ?
                Results.Json(new { accountId = session.AccountId, expiresAt = session.ExpiresAt }) :
                Failure(401, "Unauthorized");
        }).RequireRateLimiting("api");

        app.MapPost("/api/session/logout", (HttpContext context) =>
        {
            var session = Current(context);
            sessions.Revoke(session);
            if (session != null) journal.Record(SessionEvent.Logout, session.AccountId);
            context.Response.Cookies.Delete(CookieName, CookieOptionsFor(null));
            return Results.NoContent();
        }).RequireRateLimiting("api");

        app.MapMethods("/api/reviews/{id}", new[] { "GET", "POST" }, async (HttpContext context, string id) =>
        {
            var session = Current(context);
            if (!sessions.IsCurrent(session)) return Failure(401, "Unauthorized");
            if (!TryId(id, out long target)) return Failure(400, "InvalidRequest");
            if (target == session.AccountId) return Failure(403, "Forbidden");
            ReviewInput input = null;
            if (HttpMethods.IsPost(context.Request.Method))
            {
                if (!context.Request.HasJsonContentType()) return Failure(400, "InvalidRequest");
                try { input = await context.Request.ReadFromJsonAsync<ReviewInput>(context.RequestAborted); }
                catch (JsonException) { return Failure(400, "InvalidRequest"); }
                if (input == null) return Failure(400, "InvalidRequest");
            }
            return Read(context, service =>
            {
                var access = service.ReviewAccess(target);
                if (access.Status != ManagementReadStatus.Ok) return Response(access);
                return journal.Reviews.Handle(session.AccountId, target, input, access.Value.Permissions, () => sessions.IsCurrent(session));
            });
        }).RequireRateLimiting("api");

        app.MapGet("/api/status", (HttpContext context) => Read(context, service =>
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var access = service.CheckSessionEligibility();
            if (access.Status != ManagementReadStatus.Ok) return Response(access);
            timer.Stop();
            var sample = MasterSample.Load(Environment.GetEnvironmentVariable("NOSGM_MANAGEMENT_STATUS_DIR"), DateTime.UtcNow);
            var validMs = sample == null ? 0 : Math.Max(0, (int)(sample.Utc.AddSeconds(30) - DateTime.UtcNow).TotalMilliseconds);
            return Results.Json(new { checkMs = timer.ElapsedMilliseconds, sample, validMs });
        })).RequireRateLimiting("api");

        app.MapGet("/api/cases/{batch:int}", (HttpContext context, int batch) =>
            Read(context, service =>
            {
                if (batch is < 0 or > 1000000) return Failure(400, "InvalidRequest");
                var session = Current(context);
                return journal.Cases.Inbox(batch, id => service.EconomyHistory(id, 0, 1).Status,
                    () => sessions.IsCurrent(session) && !context.RequestAborted.IsCancellationRequested);
            })).RequireRateLimiting("api");

        app.MapMethods("/api/economy/{id}", new[] { "GET", "POST" }, async (HttpContext context, string id) =>
        {
            var session = Current(context);
            if (!sessions.IsCurrent(session)) return Failure(401, "Unauthorized");
            if (!TryId(id, out long target) || !TryPage(context, out int offset, out int size))
                return Failure(400, "InvalidRequest");
            CaseAction action = null;
            if (HttpMethods.IsPost(context.Request.Method))
            {
                if (!context.Request.HasJsonContentType()) return Failure(400, "InvalidRequest");
                try { action = await context.Request.ReadFromJsonAsync<CaseAction>(context.RequestAborted); }
                catch (JsonException) { return Failure(400, "InvalidRequest"); }
                if (action == null) return Failure(400, "InvalidRequest");
            }
            return Read(context, service =>
            {
                var history = service.EconomyHistory(target, offset, size);
                if (history.Status != ManagementReadStatus.Ok) return Response(history);
                long owner = 0;
                bool supervisor = false;
                if (action == null || action.Action == "Takeover")
                {
                    var access = service.ReviewAccess(session.AccountId);
                    if (access.Status != ManagementReadStatus.Ok) return Response(access);
                    supervisor = access.Value.Authority is AuthorityType.ADMIN or AuthorityType.DEV &&
                        access.Value.Permissions.HasFlag(StaffPermission.Operations);
                    if (action != null)
                    {
                        if (!supervisor || !TryId(action.ExpectedOwner, out owner) || owner == session.AccountId)
                            return Failure(403, "Forbidden");
                        var previous = service.GetAccount(owner);
                        if (previous.Status != ManagementReadStatus.Ok) return Response(previous);
                        if (previous.Value.Authority >= access.Value.Authority) return Failure(403, "Forbidden");
                    }
                }
                return journal.Cases.Handle(target, session.AccountId, history.Value, action,
                    () => sessions.IsCurrent(session), owner, supervisor);
            });
        }).RequireRateLimiting("api");

        app.MapGet("/api/investigations/{id}", (HttpContext context, string id) =>
            Read(context, service =>
            {
                if (!TryId(id, out long characterId) ||
                    !context.Request.Query.TryGetValue("type", out var raw) || raw.Count != 1 ||
                    !Enum.TryParse(raw[0], false, out InventoryType type) || !Enum.IsDefined(type))
                    return Failure(400, "InvalidRequest");
                var character = service.GetCharacter(characterId);
                if (character.Status != ManagementReadStatus.Ok) return Response(character);
                var accountId = character.Value.AccountId;
                var inventory = service.GetInventory(characterId, type, 0, 100);
                if (inventory.Status != ManagementReadStatus.Ok) return Response(inventory);
                var audit = service.GetAudit(accountId, 0, 25);
                if (audit.Status != ManagementReadStatus.Ok) return Response(audit);
                var current = service.GetCharacter(characterId);
                if (current.Status != ManagementReadStatus.Ok) return Response(current);
                var items = inventory.Value.Items;
                if (current.Value.AccountId != accountId || items.Any(i => i.CharacterId != characterId || i.Type != type)
                    || audit.Value.Items.Any(e => e.AccountId != accountId))
                    return Failure(403, "Forbidden");
                return Results.Json(new { data = new {
                    generatedUtc = DateTime.UtcNow, characterId, accountId, type,
                    inspected = items.Count, inventoryTruncated = inventory.Value.HasMore,
                    signals = Investigation.Inspect(items), activityTruncated = audit.Value.HasMore,
                    activity = audit.Value.Items.Select(e => new { e.AuditId, e.OccurredAtUtc, e.Outcome })
                } });
            })).RequireRateLimiting("api");

        app.MapPost("/api/lookup/{kind}", async (HttpContext context, string kind) =>
        {
            if (kind is not ("account" or "character") || !context.Request.HasJsonContentType())
                return Failure(400, "InvalidRequest");
            string name;
            try { name = await context.Request.ReadFromJsonAsync<string>(context.RequestAborted); }
            catch (System.Text.Json.JsonException) { return Failure(400, "InvalidRequest"); }
            return Read(context, service => kind == "account"
                ? Response(service.AccountByName(name)) : Response(service.CharacterByName(name)));
        }).RequireRateLimiting("api");

        app.MapGet("/api/accounts/{id}", (HttpContext context, string id) =>
            Read(context, service => TryId(id, out long target) ? Response(service.GetAccount(target)) : Failure(400, "InvalidRequest")))
            .RequireRateLimiting("api");
        app.MapGet("/api/accounts/{id}/characters", (HttpContext context, string id) =>
            Read(context, service => TryId(id, out long target) && TryPage(context, out int offset, out int size)
                ? Response(service.GetCharacters(target, offset, size)) : Failure(400, "InvalidRequest")))
            .RequireRateLimiting("api");
        app.MapGet("/api/characters/{id}", (HttpContext context, string id) =>
            Read(context, service => TryId(id, out long target) ? Response(service.GetCharacter(target)) : Failure(400, "InvalidRequest")))
            .RequireRateLimiting("api");
        app.MapGet("/api/characters/{id}/sheet", (HttpContext context, string id) =>
            Read(context, service => TryId(id, out long target) ? Response(service.Sheet(target)) : Failure(400, "InvalidRequest")))
            .RequireRateLimiting("api");
        app.MapGet("/api/characters/{id}/inventory", (HttpContext context, string id) =>
            Read(context, service => TryId(id, out long target) && TryPage(context, out int offset, out int size) &&
                context.Request.Query.TryGetValue("type", out var raw) && raw.Count == 1 &&
                Enum.TryParse(raw[0], false, out InventoryType type) && Enum.IsDefined(type)
                ? (context.Request.Query["details"] == "1"
                    ? Response(service.Equipment(target, type, offset, size))
                    : Response(service.GetInventory(target, type, offset, size))) : Failure(400, "InvalidRequest")))
            .RequireRateLimiting("api");
        app.MapGet("/api/accounts/{id}/command-audit", (HttpContext context, string id) =>
            Read(context, service => TryId(id, out long target) && TryPage(context, out int offset, out int size)
                ? Response(service.GetAudit(target, offset, size)) : Failure(400, "InvalidRequest")))
            .RequireRateLimiting("api");

        IResult Read(HttpContext context, Func<ManagementReadService, IResult> operation)
        {
            var session = Current(context);
            if (!sessions.IsCurrent(session)) return Failure(401, "Unauthorized");
            // Actor ID comes only from the server-side session; target inputs cannot choose the actor.
            IResult result = operation(serviceFactory(new RequestActor(session.AccountId)));
            return sessions.IsCurrent(session) ? result : Failure(401, "Unauthorized");
        }

        return app;
    }

    private static ManagementSession Current(HttpContext context) =>
        context.Items.TryGetValue(SessionItem, out object value) ? value as ManagementSession : null;

    private static CookieOptions CookieOptionsFor(DateTimeOffset? expiresAt) =>
        new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", Expires = expiresAt, IsEssential = true };

    private static IResult Asset(string name, string type)
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (stream == null) return Results.NotFound();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Results.Bytes(buffer.ToArray(), type);
    }

    private static bool TryId(string input, out long id) =>
        long.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

    private static bool TryPage(HttpContext context, out int offset, out int size)
    {
        offset = 0;
        size = 25;
        var query = context.Request.Query;
        return (!query.TryGetValue("offset", out var o) ||
                (o.Count == 1 && int.TryParse(o[0], NumberStyles.None, CultureInfo.InvariantCulture, out offset))) &&
            (!query.TryGetValue("size", out var s) ||
                (s.Count == 1 && int.TryParse(s[0], NumberStyles.None, CultureInfo.InvariantCulture, out size))) &&
            offset is >= 0 and <= ManagementReadService.MaximumOffset && size is >= 1 and <= ManagementReadService.MaximumPageSize;
    }

    private static IResult Failure(int status, string code) => Results.Json(new { status = code }, statusCode: status);

    private static IResult Response<T>(ManagementReadResult<T> result) where T : class =>
        result.Status == ManagementReadStatus.Ok ? Results.Json(new { status = "Ok", data = result.Value }) :
            Failure(result.Status switch
            {
                ManagementReadStatus.Unauthorized => 401,
                ManagementReadStatus.Forbidden => 403,
                ManagementReadStatus.InvalidRequest => 400,
                ManagementReadStatus.NotFound => 404,
                _ => 503
            }, result.Status.ToString());
}
