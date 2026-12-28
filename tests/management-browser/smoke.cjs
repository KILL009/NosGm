"use strict";
const { chromium } = require("playwright");
const fs = require("node:fs");
const path = require("node:path");
const assert = require("node:assert/strict");
const assets = path.resolve(__dirname, "../../Tools/NosGM.Management/Assets");
const output = path.resolve(process.env.RUNNER_TEMP || __dirname, "nosgm-management-preview");

(async () => {
    fs.mkdirSync(output, { recursive: true });
    const executablePath = ["/usr/bin/google-chrome", "/usr/bin/google-chrome-stable", "/usr/bin/chromium"]
        .find(p => fs.existsSync(p));
    const browser = await chromium.launch({ ...(executablePath ? { executablePath } : {}), headless: true });
    try {
        const page = await browser.newPage({ viewport: { width: 1365, height: 900 }, deviceScaleFactor: 1 });
        const events=[];
        let session = false, samples = 0, decision = "Pending";
        const errors = [];
        page.on("pageerror", error => errors.push(error.message));
        // Browser-only fixture, never a network listener or real backend. Use the actual embedded assets.
        await page.route("https://127.0.0.1:7443/**", async route => {
            const url = new URL(route.request().url());
            const local = { "/": ["index.html", "text/html"], "/console.css": ["console.css", "text/css"],
                "/console.js": ["console.js", "text/javascript"] }[url.pathname];
            if (local) return route.fulfill({ status: 200, contentType: local[1], body: fs.readFileSync(path.join(assets, local[0]), "utf8"),
                headers: { "Content-Security-Policy": "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self'; frame-ancestors 'none'" } });
            const reply = (status, value) => route.fulfill({ status, contentType: "application/json", body: JSON.stringify(value) });
            if (url.pathname === "/api/session/login") {
                session = true;
                return reply(200, { accountId: "42", expiresAt: new Date(Date.now() + 900000).toISOString() });
            }
            if (url.pathname === "/api/session") return reply(session ? 200 : 401, session ? { accountId: "42" } : { status: "Unauthorized" });
            if (url.pathname === "/api/session/logout") { session = false; return route.fulfill({ status: 204 }); }
            if (!session) return reply(401, { status: "Unauthorized" });
            if (url.pathname === "/api/lookup/account" && route.request().method()==="POST" &&
                route.request().postDataJSON()==="Prueba")
                return reply(200,{data:{accountId:"101",name:"Prueba",authority:"User"}});
            if (url.pathname === "/api/investigations/9007199254740993" && url.searchParams.get("type")==="Main")
                return reply(200,{data:{generatedUtc:new Date().toISOString(),characterId:"9007199254740993",accountId:"101",type:"Main",
                    inspected:"100",inventoryTruncated:true,activityTruncated:false,
                    signals:[{reason:"RepeatedSlot",slot:"0",itemVNum:"12",amount:"3",id:"fixture"}],
                    activity:[{auditId:"5",occurredAtUtc:new Date().toISOString(),outcome:"Denied"}]}});
            if(url.pathname==="/api/cases/1")return reply(200,{hasMore:false,items:[
                {characterId:"1003",operationId:"ghi",priority:"Normal",action:"Open",utc:"2020-01-01T00:00:00Z"}]});
            if(url.pathname==="/api/cases/0")return reply(200,{hasMore:true,items:[
                {characterId:"1001",operationId:"abc",priority:"High",action:"Claim",assignee:"42",utc:"2020-12-01T01:00:00Z"},
                {characterId:"1002",operationId:"def",priority:"Normal",action:"Resolved",utc:"2020-12-02T01:00:00Z"}]});
            if(url.pathname==="/api/economy/1001"){
                const evidence={operationId:"abc",kind:"Purchase",goldDelta:"-2",bankDelta:"0",amount:"2",signal:"StockMismatch",listingId:"45"};
                if(route.request().method()==="POST"){
                    const change=route.request().postDataJSON();
                    if(change.version!==events.length||change.operationId!=="abc")return reply(409,{});
                    events.push({actor:"42",utc:new Date().toISOString(),action:change.action});
                    return reply(200,{});
                }
                return reply(200,{data:{hasMore:false,cases:events.length?[{evidence,priority:"High",assignee:events.at(-1)?.action==="Claim"?"42":null,history:events}]:[],items:[
                    {kind:"Trade",goldDelta:"9007199254740993",bankDelta:"-20",amount:"1",signal:null},evidence]}});
            }
            if (url.pathname === "/api/reviews/101"){
                if(route.request().method()==="POST"){
                    const body=route.request().postDataJSON();
                    if(body.confirm!=="101"||body.action!=="Approve"||body.requestId!=="review1")return reply(400,{});
                    decision="Approved";
                    return reply(200,{});
                }
                return reply(200,{data:{effective:["Security"],items:[{baseline:"64",id:"review1",author:"17",state:decision,permission:"Security",proposal:"Revoke",created:new Date().toISOString()}]}});
            }
            if (url.pathname === "/api/status") return reply(200,{checkMs:"12",validMs:"30000",
                sample:samples++?null:{utc:new Date().toISOString(),workingBytes:"1048576",
                channels:[{group:"Test",channel:"1",online:"15",capacity:"100"},{group:"Test",channel:"2",online:"7",capacity:"100"}]}});
            if (url.pathname === "/api/accounts/101") return reply(200,
                { status: "Ok", data: { accountId: "101", name: "<img src=x onerror=alert(1)>", authority: "User" } });
            if (url.pathname === "/api/accounts/101/characters") return reply(200,
                { status: "Ok", data: { hasMore: false, items: [{ characterId: "9007199254740993", accountId: "101",
                    name: "Prueba sintética", level: "81", jobLevel: "50", heroLevel: "15" }] } });
            if (url.pathname === "/api/characters/9007199254740993/sheet")
                return reply(200,{data:{characterId:"9007199254740993",accountId:"101",fields:{Gold:"9007199254740993",Class:"3",MapX:"0"}}});
            if (url.pathname === "/api/characters/9007199254740993")
                return reply(200, {data:{characterId:"9007199254740993", accountId:"101", name:"Ficha de prueba", level:81}});
            if (url.pathname === "/api/characters/9007199254740993/inventory")
                return reply(403, {status:"Forbidden"});
            if (url.pathname === "/api/characters/12/inventory" && url.searchParams.get("type")==="Main") {
                const next=url.searchParams.get("offset")==="25";
                const items=(next?[[30,77,4]]:[[0,77,2],[1,78,8],[2,77,1]]).map(([slot,itemVNum,amount])=>
                    ({slot:String(slot),itemVNum:String(itemVNum),amount:String(amount)}));
                if(url.searchParams.get("details")==="1")
                    for(const item of items)item.fields={Rare:"7",Upgrade:"9",FireResistance:"23",ItemName:"Synthetic item"};
                return reply(200,{data:{items,hasMore:!next}});
            }
            return reply(404, { status: "NotFound" });
        });
        // Refuse any off-origin requests: screenshots cannot retrieve external content.
        await page.route(url => url.origin !== "https://127.0.0.1:7443", route => route.abort());
        await page.goto("https://127.0.0.1:7443/");
        await page.locator("#login").waitFor({ state: "visible" });
        await page.screenshot({ path: path.join(output, "login.png"), fullPage: true });
        await page.locator("#login-id").fill("42");
        await page.locator("#login-key").fill("A".repeat(43)); // synthetic browser fixture, not a credential
        await page.getByRole("button", { name: "Iniciar sesión" }).click();
        await page.locator("#console").waitFor({ state: "visible" });
        assert.equal(await page.locator("#login-key").inputValue(), "");
        await page.locator("#lookup").selectOption("name");
        await page.locator("#target-id").fill("Prueba");
        await page.locator("#query-form button").click();
        await page.locator("#table-body").getByText("Prueba",{exact:true}).waitFor();
        await page.locator("#lookup").selectOption("id");
        await page.locator("#target-id").fill("101");
        await page.getByRole("button", { name: "Consultar", exact: true }).click();
        await page.locator("#result").waitFor({ state: "visible" });
        assert.match(await page.locator("#table-body").innerText(), /<img src=x onerror=alert\(1\)>/);
        assert.equal(await page.locator("#table-body img").count(), 0);
        await page.getByRole("button", { name: "Ver personajes" }).click();
        await page.getByText("Prueba sintética").waitFor();
        assert.equal(await page.locator("#target-id").inputValue(),"101");
        await page.locator("[data-view=characters]").click();
        await page.locator("#target-id").fill("101");
        await page.getByRole("button", { name: "Consultar", exact: true }).click();
        await page.getByText("Prueba sintética").waitFor();
        await page.screenshot({ path: path.join(output, "console.png"), fullPage: true });
        await page.setViewportSize({ width: 390, height: 844 });
        await page.screenshot({ path: path.join(output, "mobile.png"), fullPage: true });
        const overflow = await page.evaluate(() => ({
            pageWidth: document.documentElement.scrollWidth, viewportWidth: window.innerWidth,
            elements: [...document.querySelectorAll("*")].filter(el => {
                const rect = el.getBoundingClientRect();
                return rect.width > 0 && rect.right > window.innerWidth + 1 &&
                    !el.closest(".table-scroll") && !el.closest(".sidebar nav");
            }).map(el => el.tagName + "." + el.className).slice(0, 12)
        }));
        assert.ok(overflow.pageWidth <= overflow.viewportWidth, JSON.stringify(overflow));
        await page.getByText("Abrir ficha").click();
        await page.locator("#sheet").getByText("Ficha de prueba").waitFor();
        assert.equal(await page.locator("#target-id").inputValue(),"9007199254740993");
        await page.getByText("Ver ficha avanzada").click();
        await page.locator("#sheet").getByText("Mago",{exact:true}).waitFor();
        assert.equal(await page.locator("#sheet strong").filter({hasText:"9007199254740993"}).count(),2);
        await page.getByText("Ver inventario").click();
        await page.getByText("No tienes permiso para esta consulta.").waitFor();
        assert.equal(await page.locator("#table-body tr").count(),0);
        await page.locator("#back").click();
        await page.locator("#sheet").getByText("Ficha de prueba").waitFor();
        await page.locator("#back").click();
        await page.getByText("Prueba sintética").waitFor();
        await page.getByText("Abrir ficha").click();
        await page.getByText("Ver cuenta").click();
        await page.getByText("Ver personajes").waitFor();
        await page.locator("[data-view=inventory]").click();
        await page.locator("#target-id").fill("12");
        await page.locator("#query-form button").click();
        await page.getByText("11 unidades", {exact:false}).waitFor();
        assert.equal(await page.locator("#slots > div").count(),3);
        await page.locator("#catalog").setInputFiles([
            {name:"Item.dat",mimeType:"text/plain",buffer:Buffer.from("\tVNUM\t78\t99\r\tNAME\tzts12e\r")},
            {name:"_code_es_Item.txt",mimeType:"text/plain",buffer:Buffer.from("zts12e\tHacha de prueba\r")}
        ]);
        await page.locator("#slots").getByText("Hacha de prueba",{exact:false}).waitFor();
        await page.locator("#catalog").setInputFiles({name:"local.json",mimeType:"application/json",
            buffer:Buffer.from(JSON.stringify([{vnum:77,name:"<i>Objeto</i>",icon:"◆"}]))});
        await page.locator("#slots strong").filter({hasText:"<i>Objeto</i>"}).first().waitFor();
        assert.equal(await page.locator("#slots i").count(),0);
        const png=await page.evaluate(()=>{
            const c=document.createElement("canvas");c.width=c.height=24;
            c.getContext("2d").fillRect(0,0,24,24);return c.toDataURL().split(",")[1];
        });
        await page.locator("#pictures").setInputFiles({name:"77.png",mimeType:"image/png",buffer:Buffer.from(png,"base64")});
        await page.locator("#slots canvas").first().waitFor();
        await page.locator("#load-fields").click();
        await page.locator("#slots [data-tier=high]").first().click();
        await page.locator("#object-grid").getByText("23",{exact:true}).waitFor();
        await page.keyboard.press("Escape");
        await page.locator("#object-dialog").waitFor({state:"hidden"});
        await page.locator("[name=order]").selectOption("amount");
        assert.equal(await page.locator("#table-body td").first().innerText(),"1");
        await page.locator("[name=vnum]").fill("77");
        assert.match(await page.locator("#item-summary").innerText(),/^3 unidades/);
        await page.locator("[name=slot]").fill("0");
        assert.equal(await page.locator("#table-body tr").count(),1);
        await page.locator("[name=minimum]").fill("3");
        await page.getByText("Sin coincidencias en esta página.").waitFor();
        await page.getByText("Limpiar filtros").click();
        await page.getByText("11 unidades", {exact:false}).waitFor();
        assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
        await page.locator("[name=vnum]").fill("78");
        await page.locator("#next").click();
        await page.getByText("4 unidades", {exact:false}).waitFor();
        assert.equal(await page.locator("[name=vnum]").inputValue(),"");
        await page.screenshot({path:path.join(output,"inventory-mobile.png"),fullPage:true});
        await page.locator("[data-view=investigation]").click();
        await page.locator("#target-id").fill("9007199254740993");
        await page.locator("#query-form button").click();
        await page.getByText("Ranura repetida",{exact:false}).waitFor();
        assert.match(await page.locator("#coverage").innerText(),/muestra parcial/);
        assert.match(await page.locator("#table-body").innerText(),/Denegado/);
        const pendingFile=page.waitForEvent("download");
        await page.locator("#export-case").click();
        const file=await pendingFile;
        const report=JSON.parse(fs.readFileSync(await file.path(),"utf8"));
        assert.equal(report.characterId,"9007199254740993");
        assert.equal(report.signals[0].slot,"0");
        await file.delete();
        await page.locator("[data-view=economy]").click();
        await page.locator("#target-id").fill("1001");
        await page.locator("#query-form button").click();
        await page.getByText("Descuadre de unidades",{exact:true}).waitFor();
        assert.match(await page.locator("#economy-summary").innerText(),/9007199254740991.*Banco -20.*Señales 1/);
        for(const label of ["Abrir caso","Resolver caso","Reabrir caso"])await page.getByText(label,{exact:true}).click();
        await page.getByText("Alta · Descuadre de unidades · Reabierto",{exact:true}).waitFor();
        assert.deepEqual(events.map(x=>x.action),["Open","Resolved","Reopen"]);
        const economicDownload=page.waitForEvent("download");
        await page.locator("#export-economy").click();
        const economicFile=await economicDownload;
        const economicReport=JSON.parse(fs.readFileSync(await economicFile.path(),"utf8"));
        assert.equal(economicReport.rows[0].goldDelta,"9007199254740993");
        assert.equal(economicReport.totals.gold,"9007199254740991");
        assert.equal(economicReport.cases[0].history.length,3);
        await economicFile.delete();
        await page.getByText("Tomar caso",{exact:true}).click();
        await page.getByText("Liberar caso",{exact:true}).waitFor();
        await page.locator("[data-view=inbox]").click();
        await page.getByText("2 coincidencias",{exact:false}).waitFor();
        await page.locator("#consolidate").click();
        await page.getByText("Resumen autorizado",{exact:false}).waitFor();
        assert.deepEqual(await page.locator("#metrics strong").allTextContents(),["2","1","1","2","1"]);
        await page.locator("#case-filters [name=state]").selectOption("stale");
        assert.equal(await page.locator("#inbox-rows article").count(),1);
        await page.locator("#case-filters [name=state]").selectOption("mine");
        assert.equal(await page.locator("#inbox-rows article").count(),1);
        await page.locator("#case-filters [name=priority]").selectOption("Normal");
        assert.equal(await page.locator("#inbox-rows article").count(),0);
        await page.locator("#case-filters [name=priority]").selectOption("High");
        await page.locator("#case-filters [name=date]").fill("2020-12-01");
        await page.locator("#case-filters [name=search]").fill("abc");
        await page.getByText("Ver casos",{exact:true}).click();
        await page.getByText("Liberar caso",{exact:true}).click();
        await page.getByText("Tomar caso",{exact:true}).waitFor();
        assert.equal(await page.locator("#inbox-rows article").count(),0);
        assert.equal(await page.locator("#metrics strong").count(),0);
        await page.locator("[data-view=reviews]").click();
        assert.equal(await page.locator("#economy-summary").textContent(),"");
        assert.equal(await page.locator("#signals").textContent(),"");
        await page.locator("#target-id").fill("101");
        await page.locator("#query-form button").click();
        await page.getByText("Retirar Seguridad").waitFor();
        await page.getByText("Restituir Seguridad").waitFor();
        await page.locator("#permission").selectOption("Security");
        await page.locator("#proposal").selectOption("Revoke");
        assert.match(await page.locator("#permission-preview").innerText(),/Activo → Inactivo/);
        await page.getByText("Aprobar",{exact:true}).click();
        await page.getByText("Escribe la cuenta consultada para confirmar.").waitFor();
        assert.equal(decision,"Pending");
        await page.locator("#confirm-account").fill("101");
        await page.getByText("Aprobar",{exact:true}).click();
        await page.getByText("Aprobada sin aplicar").waitFor();
        assert.equal(await page.locator("#confirm-account").inputValue(),"");
        await page.clock.install();
        await page.locator("[data-view=server]").click();
        await page.getByText("2 canales · 22 cuentas conectadas").waitFor();
        assert.equal(await page.locator("#query-form").isVisible(),false);
        assert.equal(await page.locator("#plots canvas").count(),3);
        assert.equal(await page.locator("#plots strong").allTextContents().then(v=>v.join(",")),"22,1 MiB,12 ms");
        assert.equal(await page.locator("#auto-server").isChecked(),false);
        await page.locator("#auto-server").check();
        assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
        await page.screenshot({path:path.join(output,"server-mobile.png"),fullPage:true});
        await page.clock.fastForward(16000);
        await page.getByText("Master sin datos recientes.",{exact:false}).waitFor();
        assert.equal(await page.locator("#table-body tr").count(),0);
        assert.deepEqual(await page.locator("#readings tr").first().locator("td").allTextContents().then(v=>v.slice(1)),["—","—","12"]);
        assert.equal(await page.locator("#readings tr").count(),2);
        await page.locator("#clear-history").click();
        assert.equal(await page.locator("#readings tr").count(),0);
        await page.locator("#refresh-server").click();
        await page.locator("#plots canvas").first().waitFor();
        await page.getByRole("button", { name: "Cerrar sesión" }).click();
        await page.locator("#login").waitFor({ state: "visible" });
        assert.equal(await page.locator("#table-body").innerText(), "");
        assert.equal(await page.locator("#target-id").inputValue(),"");
        assert.equal(await page.locator("#back").textContent(),"");
        assert.equal(await page.locator("#item-context").textContent(),"");
        assert.equal(await page.locator("#plots canvas").count(),0);
        assert.equal(await page.locator("#auto-server").isChecked(),false);
        assert.deepEqual(errors, []);
        console.log("PASS browser fixture: login, key cleanup, literal untrusted text, character page, mobile overflow and logout.");
    } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
