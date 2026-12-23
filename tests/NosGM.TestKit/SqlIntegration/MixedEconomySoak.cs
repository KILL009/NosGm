using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.Data.Entity.Infrastructure.Interception;
using System.Data.SqlClient;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NosGm.DAL.DAO;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Domain;

internal static partial class TradeSqlIntegration
{
    private sealed class SoakPlayer
    {
        public CharacterDTO Wallet;
        public List<ItemInstanceDTO> Items;
        public long Gold, Bank, Quantity, Revision;
        public ItemInstanceDTO Stack { get { return Items.Single(x=>x.Type==InventoryType.Main && x.Slot==0); } }
        public void Replace(ItemInstanceDTO item)
        {
            int index=Items.FindIndex(x=>x.Id==item.Id);
            Check(index>=0,"soak existing item identity");
            Items[index]=item;
        }
    }

    private sealed class SoakMetrics
    {
        public readonly List<double> Dispatch=new List<double>();
        public readonly List<double> Admission=new List<double>();
        public readonly List<double> Resume=new List<double>();
        public readonly List<double> ContextOpen=new List<double>();
        public readonly List<double> SqlTransaction=new List<double>();
        public readonly List<double> Transaction=new List<double>();
        public readonly List<double> Service=new List<double>();
        public readonly List<double> Due=new List<double>();
        public readonly List<double> Submit=new List<double>();
        public readonly List<double> Trade=new List<double>();
        public readonly List<double> Listing=new List<double>();
        public readonly List<double> Purchase=new List<double>();
        public readonly List<double> Recollect=new List<double>();
        public int Checkpoints, Attempts;
    }

    // EF6 exposes the interface, not the EF Core interceptor base class.
    private sealed class PrivateConnectionCounter : IDbConnectionInterceptor
    {
        private long opened;
        private readonly ConcurrentDictionary<Guid,byte> connectionIds=new ConcurrentDictionary<Guid,byte>();
        public long OpenedCount { get { return Interlocked.Read(ref opened); } }
        public int DistinctIds { get { return connectionIds.Count; } }
        public void Opened(DbConnection connection,DbConnectionInterceptionContext context)
        {
            var sql=connection as SqlConnection;
            if(sql==null || context.Exception!=null) return;
            Interlocked.Increment(ref opened);
            if(sql.ClientConnectionId!=Guid.Empty) connectionIds.TryAdd(sql.ClientConnectionId,0);
        }

        // Observation only: never suppress, modify or retry intercepted operations.
        public void BeganTransaction(DbConnection connection, BeginTransactionInterceptionContext context) { }
        public void BeginningTransaction(DbConnection connection, BeginTransactionInterceptionContext context) { }
        public void Closed(DbConnection connection, DbConnectionInterceptionContext context) { }
        public void Closing(DbConnection connection, DbConnectionInterceptionContext context) { }
        public void ConnectionStringGetting(DbConnection connection, DbConnectionInterceptionContext<string> context) { }
        public void ConnectionStringGot(DbConnection connection, DbConnectionInterceptionContext<string> context) { }
        public void ConnectionStringSet(DbConnection connection, DbConnectionPropertyInterceptionContext<string> context) { }
        public void ConnectionStringSetting(DbConnection connection, DbConnectionPropertyInterceptionContext<string> context) { }
        public void ConnectionTimeoutGetting(DbConnection connection, DbConnectionInterceptionContext<int> context) { }
        public void ConnectionTimeoutGot(DbConnection connection, DbConnectionInterceptionContext<int> context) { }
        public void DatabaseGetting(DbConnection connection, DbConnectionInterceptionContext<string> context) { }
        public void DatabaseGot(DbConnection connection, DbConnectionInterceptionContext<string> context) { }
        public void DataSourceGetting(DbConnection connection, DbConnectionInterceptionContext<string> context) { }
        public void DataSourceGot(DbConnection connection, DbConnectionInterceptionContext<string> context) { }
        public void Disposed(DbConnection connection, DbConnectionInterceptionContext context) { }
        public void Disposing(DbConnection connection, DbConnectionInterceptionContext context) { }
        public void EnlistedTransaction(DbConnection connection, EnlistTransactionInterceptionContext context) { }
        public void EnlistingTransaction(DbConnection connection, EnlistTransactionInterceptionContext context) { }
        public void Opening(DbConnection connection, DbConnectionInterceptionContext context) { }
        public void ServerVersionGetting(DbConnection connection, DbConnectionInterceptionContext<string> context) { }
        public void ServerVersionGot(DbConnection connection, DbConnectionInterceptionContext<string> context) { }
        public void StateGetting(DbConnection connection, DbConnectionInterceptionContext<System.Data.ConnectionState> context) { }
        public void StateGot(DbConnection connection, DbConnectionInterceptionContext<System.Data.ConnectionState> context) { }
    }

    // Observe EF6 command execution only. No query text, parameters, balances,
    // results, or connection strings are recorded. Reader time excludes
    // later result enumeration, and command timings exclude commit itself.
    private sealed class PrivateSoakCommandTiming : DbCommandInterceptor
    {
        private const string Key="NosGM.TestKit.SoakCommandStart";
        private readonly ConcurrentQueue<double>[] times={
            new ConcurrentQueue<double>(),new ConcurrentQueue<double>(),new ConcurrentQueue<double>()};
        private readonly long[] errors=new long[3];
        private readonly long[] slow=new long[3];
        private readonly ConcurrentQueue<string> slowDetails=new ConcurrentQueue<string>();
        private readonly Stopwatch clock;
        public PrivateSoakCommandTiming(Stopwatch clock) { this.clock=clock; }
        private static void Begin<T>(DbCommandInterceptionContext<T> context)
        { context.SetUserState(Key,Stopwatch.GetTimestamp()); }
        private void End<T>(int kind,DbCommandInterceptionContext<T> context)
        {
            object value=context.FindUserState(Key);
            if (!(value is long)) return;
            double ms=(Stopwatch.GetTimestamp()-(long)value)*1000.0/Stopwatch.Frequency;
            times[kind].Enqueue(ms);
            if(context.Exception!=null) Interlocked.Increment(ref errors[kind]);
            if(ms>=250 && Interlocked.Increment(ref slow[kind])<=64)
                slowDetails.Enqueue(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "[SQL soak slow command] elapsed_ms={0} kind={1} duration_ms={2:F2} error={3}",
                    clock.ElapsedMilliseconds,kind,ms,context.Exception!=null));
        }
        public override void ReaderExecuting(DbCommand c,DbCommandInterceptionContext<DbDataReader> x) { Begin(x); }
        public override void ReaderExecuted(DbCommand c,DbCommandInterceptionContext<DbDataReader> x) { End(0,x); }
        public override void ScalarExecuting(DbCommand c,DbCommandInterceptionContext<object> x) { Begin(x); }
        public override void ScalarExecuted(DbCommand c,DbCommandInterceptionContext<object> x) { End(1,x); }
        public override void NonQueryExecuting(DbCommand c,DbCommandInterceptionContext<int> x) { Begin(x); }
        public override void NonQueryExecuted(DbCommand c,DbCommandInterceptionContext<int> x) { End(2,x); }
        public void Report(long expected)
        {
            long count=0;
            for(int k=0;k<times.Length;k++)
            {
                var sorted=times[k].OrderBy(v=>v).ToArray(); count+=sorted.Length;
                if(sorted.Length==0) continue;
                Console.WriteLine("[SQL soak command] kind={0} count={1} p50_ms={2:F2} p95_ms={3:F2} p99_ms={4:F2} max_ms={5:F2} over_250={6} errors={7}",
                    new[]{"reader","scalar","nonquery"}[k],sorted.Length,Percentile(sorted,0.5),Percentile(sorted,0.95),Percentile(sorted,0.99),sorted.Last(),slow[k],errors[k]);
            }
            Equal(expected,count,"EF command timing observation count");
            foreach(var sample in slowDetails) Console.WriteLine(sample);
        }
    }

    // EF6 callbacks observe Commit(), not the entire DAO operation.
    // Transactions performed directly through ADO.NET are not counted here.
    private sealed class PrivateCommitTiming : IDbTransactionInterceptor
    {
        private const string Key="NosGM.TestKit.CommitStart";
        private readonly ConcurrentQueue<double> times=new ConcurrentQueue<double>();
        private readonly ConcurrentQueue<string> details=new ConcurrentQueue<string>();
        private long started,errors,slow;
        private readonly Stopwatch clock;
        public PrivateCommitTiming(Stopwatch clock) { this.clock=clock; }
        public void Committing(DbTransaction transaction,DbTransactionInterceptionContext context)
        { Interlocked.Increment(ref started); context.SetUserState(Key,Stopwatch.GetTimestamp()); }
        public void Committed(DbTransaction transaction,DbTransactionInterceptionContext context)
        {
            object value=context.FindUserState(Key);
            if(!(value is long)) return;
            double ms=(Stopwatch.GetTimestamp()-(long)value)*1000.0/Stopwatch.Frequency;
            times.Enqueue(ms);
            if(context.Exception!=null) Interlocked.Increment(ref errors);
            if(ms>=250 && Interlocked.Increment(ref slow)<=64)
                details.Enqueue(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "[SQL soak slow commit] elapsed_ms={0} duration_ms={1:F2} error={2}",clock.ElapsedMilliseconds,ms,context.Exception!=null));
        }
        public void ConnectionGetting(DbTransaction t,DbTransactionInterceptionContext<DbConnection> c) { }
        public void ConnectionGot(DbTransaction t,DbTransactionInterceptionContext<DbConnection> c) { }
        public void Disposed(DbTransaction t,DbTransactionInterceptionContext c) { }
        public void Disposing(DbTransaction t,DbTransactionInterceptionContext c) { }
        public void IsolationLevelGetting(DbTransaction t,DbTransactionInterceptionContext<System.Data.IsolationLevel> c) { }
        public void IsolationLevelGot(DbTransaction t,DbTransactionInterceptionContext<System.Data.IsolationLevel> c) { }
        public void RolledBack(DbTransaction t,DbTransactionInterceptionContext c) { }
        public void RollingBack(DbTransaction t,DbTransactionInterceptionContext c) { }
        public void Report()
        {
            var sorted=times.OrderBy(v=>v).ToArray();
            Equal(started,(long)sorted.Length,"EF commit callback count");
            Console.WriteLine("[SQL soak commit coverage] count={0} errors={1} over_250={2}",sorted.Length,errors,slow);
            if(sorted.Length>0)
                Console.WriteLine("[SQL soak commit] count={0} p50_ms={1:F2} p95_ms={2:F2} p99_ms={3:F2} max_ms={4:F2}",
                    sorted.Length,Percentile(sorted,0.5),Percentile(sorted,0.95),Percentile(sorted,0.99),sorted.Last());
            foreach(var detail in details) Console.WriteLine(detail);
        }
    }

    private sealed class SoakPressureSample
    {
        public long Elapsed,Reads,Writes,ReadStall,WriteStall,ReadBytes,WriteBytes;
        public long LogWrites,LogWriteStall,LogBytesWritten,DataPages,LogPages,LogUsedBytes;
        public int DataGrowth,LogGrowth,DataPercentGrowth,LogPercentGrowth,Durability;
        public int Active,Waiting,Limit,WorkerUsed,IoUsed,Blocked,Sessions;
        public string Waits;
        public long WaitMax;
    }

    private static void ReportSoakPressureSamples(List<SoakPressureSample> samples)
    {
        Check(samples.Count>1,"multiple pressure and SQL file IO observations");
        var first=samples.First(); var last=samples.Last();
        Console.WriteLine("[SQL soak pressure summary] samples={0} max_worker_used={1} max_io_used={2} max_active={3} max_waiting={4} min_limit={5} max_limit={6} max_wait_ms={7} reads_delta={8} writes_delta={9} read_stall_ms_delta={10} write_stall_ms_delta={11} read_bytes_delta={12} write_bytes_delta={13}",
            samples.Count,samples.Max(s=>s.WorkerUsed),samples.Max(s=>s.IoUsed),samples.Max(s=>s.Active),samples.Max(s=>s.Waiting),
            samples.Min(s=>s.Limit),samples.Max(s=>s.Limit),samples.Max(s=>s.WaitMax),
            last.Reads-first.Reads,last.Writes-first.Writes,last.ReadStall-first.ReadStall,last.WriteStall-first.WriteStall,
            last.ReadBytes-first.ReadBytes,last.WriteBytes-first.WriteBytes);
        Check(samples.All(s=>s.Durability==0),"full SQL durability throughout soak");
        Check(samples.Zip(samples.Skip(1),(a,b)=>b.LogWrites>=a.LogWrites && b.LogWriteStall>=a.LogWriteStall &&
            b.LogBytesWritten>=a.LogBytesWritten).All(x=>x),"monotonic log file IO counters");
        long logWrites=last.LogWrites-first.LogWrites, logStall=last.LogWriteStall-first.LogWriteStall;
        Console.WriteLine("[SQL soak log IO] writes_delta={0} write_stall_ms_delta={1} avg_write_stall_ms={2:F4} bytes_written_delta={3} data_pages_start={4} data_pages_end={5} log_pages_start={6} log_pages_end={7} log_used_bytes_max={8} data_growth={9} data_percent_growth={10} log_growth={11} log_percent_growth={12} delayed_durability=DISABLED",
            logWrites,logStall,logWrites==0?0:logStall/(double)logWrites,last.LogBytesWritten-first.LogBytesWritten,
            first.DataPages,last.DataPages,first.LogPages,last.LogPages,samples.Max(s=>s.LogUsedBytes),
            first.DataGrowth,first.DataPercentGrowth,first.LogGrowth,first.LogPercentGrowth);
        int growthWindows=0;
        for(int i=1;i<samples.Count;i++)
        {
            var a=samples[i-1]; var b=samples[i];
            if(a.DataPages==b.DataPages && a.LogPages==b.LogPages) continue;
            growthWindows++;
            Console.WriteLine("[SQL soak file size change] elapsed_ms={0} interval_ms={1} data_pages_delta={2} log_pages_delta={3} log_write_stall_ms_delta={4} waits={5} waiting={6}",
                b.Elapsed,b.Elapsed-a.Elapsed,b.DataPages-a.DataPages,b.LogPages-a.LogPages,b.LogWriteStall-a.LogWriteStall,b.Waits,b.Waiting);
        }
        Console.WriteLine("[SQL soak growth summary] size_change_windows={0}",growthWindows);
        // Rank sampled windows, not individual operations. IO counters are
        // cumulative and sampled deltas cannot prove an individual wait cause.
        var windows=samples.Skip(1).Select((s,i)=>new {Sample=s,Previous=samples[i],
            ReadStall=s.ReadStall-samples[i].ReadStall,WriteStall=s.WriteStall-samples[i].WriteStall}).ToArray();
        foreach(var w in windows.OrderByDescending(x=>x.Sample.Waiting).ThenByDescending(x=>x.Sample.WaitMax)
            .ThenByDescending(x=>x.ReadStall+x.WriteStall).Take(12))
        {
            var s=w.Sample;
            Console.WriteLine("[SQL soak pressure window] elapsed_ms={0} interval_ms={1} round={2} active={3} waiting={4} limit={5} worker_used={6} io_used={7} blocked={8} sessions={9} wait_max_ms={10} waits={11} reads={12} writes={13} read_stall_ms={14} write_stall_ms={15}",
                s.Elapsed,s.Elapsed-w.Previous.Elapsed,s.Elapsed/30000+1,s.Active,s.Waiting,s.Limit,s.WorkerUsed,s.IoUsed,s.Blocked,s.Sessions,s.WaitMax,s.Waits,
                s.Reads-w.Previous.Reads,s.Writes-w.Previous.Writes,w.ReadStall,w.WriteStall);
        }
        foreach(var w in windows.OrderByDescending(x=>x.Sample.LogWriteStall-x.Previous.LogWriteStall).Take(10))
            Console.WriteLine("[SQL soak log IO window] elapsed_ms={0} interval_ms={1} log_writes={2} log_write_stall_ms={3} log_bytes={4} waiting={5} waits={6}",
                w.Sample.Elapsed,w.Sample.Elapsed-w.Previous.Elapsed,w.Sample.LogWrites-w.Previous.LogWrites,
                w.Sample.LogWriteStall-w.Previous.LogWriteStall,w.Sample.LogBytesWritten-w.Previous.LogBytesWritten,w.Sample.Waiting,w.Sample.Waits);
        foreach(var w in windows.OrderByDescending(x=>x.ReadStall+x.WriteStall).Take(5))
            Console.WriteLine("[SQL soak IO window] elapsed_ms={0} read_stall_ms={1} write_stall_ms={2} reads={3} writes={4}",
                w.Sample.Elapsed,w.ReadStall,w.WriteStall,w.Sample.Reads-w.Previous.Reads,w.Sample.Writes-w.Previous.Writes);
    }

    private static ItemInstanceDTO CopySoakItem(ItemInstanceDTO item)
    {
        return JsonConvert.DeserializeObject<ItemInstanceDTO>(JsonConvert.SerializeObject(item));
    }

    private static async Task SoakCheckpoint(SoakPlayer player,SoakMetrics metrics,Stopwatch clock,long due)
    {
        metrics.Dispatch.Add(Math.Max(0,clock.Elapsed.TotalMilliseconds-due));
        // Explicit synthetic faucets: the independently computed conservation
        // ledger accounts for every minted unit and all bazaar taxes.
        player.Wallet.Gold+=1000;
        player.Stack.Amount++;
        var timing=new CharacterDAO.CheckpointTiming();
        var watch=Stopwatch.StartNew();
        Equal(SaveResult.Updated,await new CharacterDAO().SaveEconomyAsync(player.Wallet,player.Items,
            new ItemInstanceDTO[0],timing).ConfigureAwait(false),"soak checkpoint");
        metrics.Submit.Add(watch.Elapsed.TotalMilliseconds);
        metrics.Due.Add(Math.Max(0,clock.Elapsed.TotalMilliseconds-due));
        metrics.Admission.Add(timing.AdmissionWaitMs);
        metrics.Resume.Add(timing.AdmissionResumeMs);
        metrics.ContextOpen.Add(timing.ContextOpenMs);
        metrics.SqlTransaction.Add(timing.SqlTransactionMs);
        metrics.Transaction.Add(timing.TransactionAttemptsMs);
        metrics.Service.Add(timing.ServiceMs);
        metrics.Attempts+=timing.Attempts;
        metrics.Checkpoints++;
        player.Gold+=1000; player.Quantity++; player.Revision++;
        Equal(player.Revision,player.Wallet.PersistedWalletRevision.Value,"checkpoint revision");
    }

    private static void SoakTrade(SoakPlayer left,SoakPlayer right,SoakMetrics metrics)
    {
        var a=left.Stack; var b=right.Stack;
        var aa=CopySoakItem(a); var bb=CopySoakItem(b);
        aa.Amount--; bb.Amount++;
        var plan=new TradeCommitDTO {
            OperationId=Guid.NewGuid(),FirstCharacterId=left.Wallet.CharacterId,SecondCharacterId=right.Wallet.CharacterId,
            FirstSessionEpoch=left.Wallet.EconomySessionEpoch,SecondSessionEpoch=right.Wallet.EconomySessionEpoch,
            FirstWalletRevisionBefore=left.Wallet.PersistedWalletRevision,SecondWalletRevisionBefore=right.Wallet.PersistedWalletRevision,
            FirstGoldBefore=left.Wallet.Gold,SecondGoldBefore=right.Wallet.Gold,
            FirstGoldAfter=left.Wallet.Gold-5,SecondGoldAfter=right.Wallet.Gold+5,
            FirstGoldBankBefore=left.Wallet.GoldBank,SecondGoldBankBefore=right.Wallet.GoldBank,
            FirstGoldBankAfter=left.Wallet.GoldBank,SecondGoldBankAfter=right.Wallet.GoldBank
        };
        plan.BeforeItems.AddRange(new[] {a,b}); plan.AfterItems.AddRange(new[] {aa,bb});
        var watch=Stopwatch.StartNew();
        Equal(TradeCommitResult.Success,new TradeCommitDAO().Commit(plan),"soak trade commit");
        metrics.Trade.Add(watch.Elapsed.TotalMilliseconds);
        left.Replace(aa); right.Replace(bb);
        left.Wallet.MarkWalletPersisted(plan.FirstGoldAfter,plan.FirstGoldBankAfter);
        right.Wallet.MarkWalletPersisted(plan.SecondGoldAfter,plan.SecondGoldBankAfter);
        left.Wallet.Gold=plan.FirstGoldAfter; right.Wallet.Gold=plan.SecondGoldAfter;
        left.Wallet.PersistedWalletRevision=plan.FirstWalletRevisionAfter;
        right.Wallet.PersistedWalletRevision=plan.SecondWalletRevisionAfter;
        left.Gold-=5; right.Gold+=5; left.Quantity--; right.Quantity++;
        left.Revision++; right.Revision++;
    }

    private static void SoakBazaar(SoakPlayer seller,SoakPlayer buyer,SoakMetrics metrics)
    {
        var source=seller.Stack;
        var remaining=CopySoakItem(source); remaining.Amount--;
        var listed=CopySoakItem(source);
        listed.Id=Guid.NewGuid(); listed.EquipmentSerialId=Guid.NewGuid(); listed.PersistedVersion=null;
        listed.Amount=1; listed.Type=InventoryType.Bazaar;
        var list=new BazaarListingDTO {
            OperationId=Guid.NewGuid(),SellerAccountId=seller.Wallet.AccountId,SellerCharacterId=seller.Wallet.CharacterId,
            SellerSessionEpoch=seller.Wallet.EconomySessionEpoch,SellerWalletRevisionBefore=seller.Wallet.PersistedWalletRevision,
            GoldBefore=seller.Wallet.Gold,GoldAfter=seller.Wallet.Gold,MaximumGold=1000000000,
            SourceBefore=source,SourceAfter=remaining,BazaarItemAfter=listed,
            Listing=new BazaarItemDTO {Price=100,Amount=1,Duration=24,ItemInstanceId=listed.Id,
                SellerId=seller.Wallet.CharacterId,RegistrationIP="127.0.0.1",CurrentIp="127.0.0.1"}
        };
        var watch=Stopwatch.StartNew();
        Equal(BazaarListingResult.Success,new BazaarListingLiveStateDAO().Commit(list),"soak bazaar listing");
        metrics.Listing.Add(watch.Elapsed.TotalMilliseconds);
        Equal(500L,list.Tax,"known standard listing tax");
        seller.Replace(list.SourceAfter);
        seller.Wallet.Gold=list.GoldAfter;
        seller.Wallet.MarkWalletPersisted(list.GoldAfter,seller.Wallet.GoldBank);
        seller.Wallet.PersistedWalletRevision=list.SellerWalletRevisionAfter;
        seller.Gold-=500; seller.Quantity--; seller.Revision++;

        var before=buyer.Stack; var after=CopySoakItem(before); after.Amount++;
        var purchase=new BazaarPurchaseDTO {
            OperationId=Guid.NewGuid(),BazaarItemId=list.Listing.BazaarItemId,
            BuyerAccountId=buyer.Wallet.AccountId,BuyerCharacterId=buyer.Wallet.CharacterId,
            BuyerSessionEpoch=buyer.Wallet.EconomySessionEpoch,BuyerWalletRevisionBefore=buyer.Wallet.PersistedWalletRevision,
            SellerCharacterId=seller.Wallet.CharacterId,BazaarItemInstanceId=listed.Id,
            ItemVNum=listed.ItemVNum,Amount=1,UnitPrice=100,BazaarAmountBefore=1,BazaarAmountAfter=0,
            BuyerGoldBefore=buyer.Wallet.Gold,BuyerGoldAfter=buyer.Wallet.Gold-100,
            BuyerGoldBankBefore=buyer.Wallet.GoldBank,BuyerGoldBankAfter=buyer.Wallet.GoldBank
        };
        purchase.BuyerItemsBefore.Add(before); purchase.BuyerItemsAfter.Add(after);
        watch.Restart();
        Equal(BazaarPurchaseResult.Success,new BazaarPurchaseDAO().Commit(purchase),"soak bazaar purchase");
        metrics.Purchase.Add(watch.Elapsed.TotalMilliseconds);
        buyer.Replace(after); buyer.Wallet.Gold=purchase.BuyerGoldAfter;
        buyer.Wallet.MarkWalletPersisted(purchase.BuyerGoldAfter,purchase.BuyerGoldBankAfter);
        buyer.Wallet.PersistedWalletRevision=purchase.BuyerWalletRevisionAfter;
        buyer.Gold-=100; buyer.Quantity++; buyer.Revision++;

        var collect=new BazaarRecollectDTO {
            OperationId=Guid.NewGuid(),BazaarItemId=list.Listing.BazaarItemId,
            SellerCharacterId=seller.Wallet.CharacterId,SellerSessionEpoch=seller.Wallet.EconomySessionEpoch,
            SellerWalletRevisionBefore=seller.Wallet.PersistedWalletRevision,BazaarItemInstanceId=listed.Id,
            ItemVNum=listed.ItemVNum,ListingAmount=1,RemainingAmount=0,SoldAmount=1,UnitPrice=100,
            Tax=10,Proceeds=90,GoldBefore=seller.Wallet.Gold,GoldAfter=seller.Wallet.Gold+90
        };
        watch.Restart();
        Equal(BazaarRecollectResult.Success,new BazaarRecollectDAO().Commit(collect),"soak bazaar recollect");
        metrics.Recollect.Add(watch.Elapsed.TotalMilliseconds);
        Equal(10L,collect.Tax,"known sale tax");
        Equal(90L,collect.Proceeds,"known seller proceeds");
        seller.Wallet.Gold=collect.GoldAfter;
        seller.Wallet.MarkWalletPersisted(collect.GoldAfter,seller.Wallet.GoldBank);
        seller.Wallet.PersistedWalletRevision=collect.SellerWalletRevisionAfter;
        seller.Gold+=90; seller.Revision++;
    }

    private static void ReportSoakLatency(string phase,IEnumerable<double> samples)
    {
        var sorted=samples.OrderBy(x=>x).ToArray();
        Check(sorted.Length>0,"soak "+phase+" samples");
        Console.WriteLine("[SQL soak latency] phase={0} samples={1} p50_ms={2:F2} p95_ms={3:F2} p99_ms={4:F2} max_ms={5:F2}",
            phase,sorted.Length,Percentile(sorted,0.5),Percentile(sorted,0.95),Percentile(sorted,0.99),sorted.Last());
    }

    private static void ReportSoakTailCorrelation(SoakMetrics[] metrics)
    {
        // Each pair has exactly two checkpoints per round. Correlate the
        // recorded timings after the workload, without changing pacing or gate
        // behavior. Percentiles of different phases are not additive.
        foreach(var m in metrics)
            Check(m.Submit.Count==m.Due.Count && m.Submit.Count==m.Dispatch.Count &&
                m.Submit.Count==m.Admission.Count && m.Submit.Count==m.Resume.Count &&
                m.Submit.Count==m.ContextOpen.Count && m.Submit.Count==m.SqlTransaction.Count &&
                m.Submit.Count==m.Service.Count,"correlated checkpoint phase sample counts");
        var samples=metrics.SelectMany((m,pair)=>m.Submit.Select((submit,index)=>new {
            Pair=pair, Round=index/2, Sequence=index%2, Submit=submit, Due=m.Due[index],
            Dispatch=m.Dispatch[index], Admission=m.Admission[index], Resume=m.Resume[index],
            ContextOpen=m.ContextOpen[index], SqlTransaction=m.SqlTransaction[index], Service=m.Service[index]
        })).ToArray();
        foreach(var round in samples.GroupBy(s=>s.Round).OrderBy(g=>g.Key))
        {
            var sorted=round.Select(s=>s.Submit).OrderBy(v=>v).ToArray();
            Console.WriteLine("[SQL soak round] round={0} samples={1} submit_p99_ms={2:F2} max_ms={3:F2}",
                round.Key+1,sorted.Length,Percentile(sorted,0.99),sorted.Last());
            var admission=round.Select(s=>s.Admission).OrderBy(v=>v).ToArray();
            var dispatch=round.Select(s=>s.Dispatch).OrderBy(v=>v).ToArray();
            var transaction=round.Select(s=>s.SqlTransaction).OrderBy(v=>v).ToArray();
            Console.WriteLine("[SQL soak round pressure] round={0} admission_p99_ms={1:F2} admission_max_ms={2:F2} dispatch_p99_ms={3:F2} dispatch_max_ms={4:F2} transaction_p99_ms={5:F2} transaction_max_ms={6:F2} submit_over_1000={7} admission_over_1000={8}",
                round.Key+1,Percentile(admission,0.99),admission.Last(),Percentile(dispatch,0.99),dispatch.Last(),
                Percentile(transaction,0.99),transaction.Last(),sorted.Count(v=>v>1000),admission.Count(v=>v>1000));
        }
        foreach(var s in samples.OrderByDescending(x=>x.Submit).Take(10))
            Console.WriteLine("[SQL soak tail] round={0} pair={1} sequence={2} submit_ms={3:F2} due_ms={4:F2} dispatch_ms={5:F2} admission_ms={6:F2} resume_ms={7:F2} context_open_ms={8:F2} sql_transaction_ms={9:F2} service_ms={10:F2}",
                s.Round+1,s.Pair,s.Sequence,s.Submit,s.Due,s.Dispatch,s.Admission,s.Resume,s.ContextOpen,s.SqlTransaction,s.Service);
    }

    private static SoakPlayer LoadSoakPlayer(long id,int rows)
    {
        var dao=new CharacterDAO();
        var loaded=dao.LoadById(id);
        var session=dao.BeginEconomySession(loaded.AccountId,id);
        Check(session!=null && session.EconomySessionEpoch>0,"soak session");
        var items=new ItemInstanceDAO().LoadByCharacterId(id).OrderBy(i=>i.Id).ToList();
        Equal(rows,items.Count,"soak rows");
        return new SoakPlayer {Wallet=session,Items=items,Gold=session.Gold,Bank=session.GoldBank,
            Quantity=items.Sum(i=>(long)i.Amount),Revision=session.PersistedWalletRevision.Value};
    }

    private static void VerifySoakPlayer(SoakPlayer player,int rows)
    {
        var durable=new CharacterDAO().LoadById(player.Wallet.CharacterId);
        Equal(player.Gold,durable.Gold,"soak owner gold");
        Equal(player.Bank,durable.GoldBank,"soak owner bank");
        Equal(player.Revision,durable.PersistedWalletRevision.Value,"soak owner wallet revision");
        var durableItems=new ItemInstanceDAO().LoadByCharacterId(player.Wallet.CharacterId).ToDictionary(x=>x.Id);
        Equal(rows,durableItems.Count,"soak owner rows");
        Equal(player.Quantity,durableItems.Values.Sum(x=>(long)x.Amount),"soak owner quantity");
        foreach(var expected in player.Items)
        {
            ItemInstanceDTO actual;
            Check(durableItems.TryGetValue(expected.Id,out actual),"soak item identity exact");
            Equal(expected.CharacterId,actual.CharacterId,"soak item owner");
            Equal(expected.Amount,actual.Amount,"soak item amount");
            Equal(expected.ItemVNum,actual.ItemVNum,"soak item template");
            Equal(expected.Type,actual.Type,"soak item type");
            Equal(expected.Slot,actual.Slot,"soak item slot");
            Equal(expected.EquipmentSerialId,actual.EquipmentSerialId,"soak item serial");
            Equal(expected.PersistedVersion,actual.PersistedVersion,"soak item rowversion");
        }
    }

    private static void MixedEconomySmoke()
    {
        // Runs in the ordinary unpooled advanced suite before the long jobs.
        // FreshFixture has already created the private database and trade ledger.
        foreach(string migration in new[] {"BazaarListingOperation.sql","BazaarPurchaseOperation.sql","BazaarRecollectOperation.sql"})
            Execute(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,migration)));
        var owners=SeedConcurrentOwners(4,40);
        var players=owners.Select(id=>LoadSoakPlayer(id,40)).ToArray();
        long initialGold=players.Sum(p=>p.Gold), initialItems=players.Sum(p=>p.Quantity);
        var clock=Stopwatch.StartNew(); var metrics=new SoakMetrics();
        foreach(var player in players)
            SoakCheckpoint(player,metrics,clock,0).GetAwaiter().GetResult();
        SoakTrade(players[0],players[1],metrics);
        SoakBazaar(players[2],players[3],metrics);
        foreach(var player in players) VerifySoakPlayer(player,40);
        Equal(4,metrics.Checkpoints,"mixed smoke four checkpoints");
        Equal(1,metrics.Trade.Count,"mixed smoke one trade");
        Equal(1,metrics.Listing.Count,"mixed smoke one listing");
        Equal(1,metrics.Purchase.Count,"mixed smoke one purchase");
        Equal(1,metrics.Recollect.Count,"mixed smoke one recollection");
        Equal(0,Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.BazaarItem")),"mixed smoke no listings remain");
        Equal(initialGold+4000-510,Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Gold)) FROM dbo.[Character]")),"mixed smoke exact gold");
        Equal(initialItems+4,Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Amount)) FROM dbo.ItemInstance")),"mixed smoke exact quantity");
    }

    private static void RunMixedEconomySoak(int minutes,bool pooled)
    {
        Check(minutes==5 || minutes==15 || minutes==30,"allowed soak duration");
        FreshFixture();
        foreach(string migration in new[] {"BazaarListingOperation.sql","BazaarPurchaseOperation.sql","BazaarRecollectOperation.sql"})
            Execute(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,migration)));
        const int count=250, rows=40, period=30000;
        int rounds=minutes*60000/period;
        var owners=SeedConcurrentOwners(count,rows);
        var players=owners.Select(id=>LoadSoakPlayer(id,rows)).ToArray();
        long gold=players.Sum(p=>p.Gold), bank=players.Sum(p=>p.Bank), qty=players.Sum(p=>p.Quantity);
        var commands=new PrivateCommandCounter(); var connections=new PrivateConnectionCounter();
        var metrics=Enumerable.Range(0,count/2).Select(_=>new SoakMetrics()).ToArray();
        int samples=0,maxBlocked=0,maxSessions=0,maxActive=0,maxQueued=0;
        var before=CharacterDAO.ReadCheckpointPressure();
        var clock=new Stopwatch();
        var commandTiming=new PrivateSoakCommandTiming(clock);
        var commitTiming=new PrivateCommitTiming(clock);
        var pressureSamples=new List<SoakPressureSample>();
        var start=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        StartCheckpointDiagnostics();
        try
        {
            using(var stop=new CancellationTokenSource())
            using(var monitorStop=new CancellationTokenSource())
            // Bound non-checkpoint workload independently; the production
            // checkpoint gate still decides how many checkpoint SQL contexts open.
            using(var market=new SemaphoreSlim(2,2))
            {
                DbInterception.Add(commands); DbInterception.Add(connections); DbInterception.Add(commandTiming); DbInterception.Add(commitTiming);
                var monitor=Task.Factory.StartNew(()=>{
                    using(var client=Open())
                    using(var cmd=client.CreateCommand())
                    {
                        cmd.CommandTimeout=5;
                        cmd.CommandText=@"SELECT
                        (SELECT COUNT(*) FROM sys.dm_exec_requests WHERE database_id=DB_ID()
                            AND session_id<>@@SPID AND (blocking_session_id>0 OR wait_type LIKE N'LCK_M_%')),
                        (SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE database_id=DB_ID()
                            AND is_user_process=1 AND session_id<>@@SPID);
                        SELECT COALESCE(wait_type,N'RUNNING'),COUNT(*),MAX(CONVERT(bigint,wait_time))
                        FROM sys.dm_exec_requests WHERE database_id=DB_ID() AND session_id<>@@SPID
                        GROUP BY COALESCE(wait_type,N'RUNNING');
                        SELECT COALESCE(SUM(num_of_reads),0),COALESCE(SUM(num_of_writes),0),
                            COALESCE(SUM(io_stall_read_ms),0),COALESCE(SUM(io_stall_write_ms),0),
                            COALESCE(SUM(num_of_bytes_read),0),COALESCE(SUM(num_of_bytes_written),0)
                        FROM sys.dm_io_virtual_file_stats(DB_ID(),NULL);
                        SELECT v.num_of_writes,v.io_stall_write_ms,v.num_of_bytes_written
                        FROM sys.dm_io_virtual_file_stats(DB_ID(),NULL) v
                        JOIN sys.database_files f ON f.file_id=v.file_id WHERE f.type=1;
                        SELECT CONVERT(bigint,d.size),CONVERT(bigint,l.size),d.growth,l.growth,
                            CONVERT(int,d.is_percent_growth),CONVERT(int,l.is_percent_growth),
                            CONVERT(int,s.delayed_durability),u.used_log_space_in_bytes
                        FROM sys.database_files d CROSS JOIN sys.database_files l
                        CROSS JOIN sys.dm_db_log_space_usage u
                        CROSS JOIN sys.databases s
                        WHERE d.type=0 AND l.type=1 AND s.database_id=DB_ID();";
                        while(!monitorStop.IsCancellationRequested)
                        {
                            var sample=new SoakPressureSample {Elapsed=clock.ElapsedMilliseconds};
                            using(var reader=cmd.ExecuteReader())
                            {
                                Check(reader.Read(),"soak SQL sample");
                                samples++;
                                sample.Blocked=reader.GetInt32(0); sample.Sessions=reader.GetInt32(1);
                                maxBlocked=Math.Max(maxBlocked,sample.Blocked);
                                maxSessions=Math.Max(maxSessions,sample.Sessions);
                                Check(reader.NextResult(),"soak request wait sample");
                                var waits=new List<string>();
                                while(reader.Read())
                                {
                                    waits.Add(reader.GetString(0)+":"+reader.GetInt32(1));
                                    sample.WaitMax=Math.Max(sample.WaitMax,reader.GetInt64(2));
                                }
                                sample.Waits=waits.Count==0?"none":string.Join(",",waits);
                                Check(reader.NextResult() && reader.Read(),"soak file IO sample");
                                sample.Reads=reader.GetInt64(0); sample.Writes=reader.GetInt64(1);
                                sample.ReadStall=reader.GetInt64(2); sample.WriteStall=reader.GetInt64(3);
                                sample.ReadBytes=reader.GetInt64(4); sample.WriteBytes=reader.GetInt64(5);
                                Check(reader.NextResult() && reader.Read(),"private log file IO sample");
                                sample.LogWrites=reader.GetInt64(0); sample.LogWriteStall=reader.GetInt64(1);
                                sample.LogBytesWritten=reader.GetInt64(2);
                                Check(!reader.Read(),"single private log file");
                                Check(reader.NextResult() && reader.Read(),"private file growth and durability sample");
                                sample.DataPages=reader.GetInt64(0); sample.LogPages=reader.GetInt64(1);
                                sample.DataGrowth=reader.GetInt32(2); sample.LogGrowth=reader.GetInt32(3);
                                sample.DataPercentGrowth=reader.GetInt32(4); sample.LogPercentGrowth=reader.GetInt32(5);
                                sample.Durability=reader.GetInt32(6); sample.LogUsedBytes=reader.GetInt64(7);
                                Check(sample.Durability==0,"private database delayed durability disabled");
                                Check(!reader.Read(),"exactly one data and log file");
                            }
                            var state=CharacterDAO.ReadCheckpointPressure();
                            sample.Active=state.Active; sample.Waiting=state.Waiting; sample.Limit=state.Limit;
                            int availableWorker,availableIo,maxWorker,maxIo;
                            ThreadPool.GetAvailableThreads(out availableWorker,out availableIo);
                            ThreadPool.GetMaxThreads(out maxWorker,out maxIo);
                            sample.WorkerUsed=maxWorker-availableWorker; sample.IoUsed=maxIo-availableIo;
                            pressureSamples.Add(sample);
                            maxActive=Math.Max(maxActive,state.Active); maxQueued=Math.Max(maxQueued,state.Waiting);
                            if(monitorStop.Token.WaitHandle.WaitOne(1000)) break;
                        }
                    }
                },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
                var workers=Enumerable.Range(0,count/2).Select(async pair=>{
                    var m=metrics[pair]; var left=players[pair*2]; var right=players[pair*2+1];
                    await start.Task.ConfigureAwait(false);
                    for(int round=0;round<rounds;round++)
                    {
                        long due=round*(long)period+NosGm.Core.Threading.CheckpointSchedule.DueOffsetMs(pair,count/2,period,0);
                        int delay=(int)Math.Max(0,due-clock.ElapsedMilliseconds);
                        if(delay>0) await Task.Delay(delay,stop.Token).ConfigureAwait(false);
                        stop.Token.ThrowIfCancellationRequested();
                        // One in-flight mutation per synthetic player, no
                        // shared DTOs across pairs or unsafe external retries.
                        await SoakCheckpoint(left,m,clock,due).ConfigureAwait(false);
                        await SoakCheckpoint(right,m,clock,due).ConfigureAwait(false);
                        if((pair+round)%10==0 || (pair+round)%5==0)
                        {
                            await market.WaitAsync(stop.Token).ConfigureAwait(false);
                            try
                            {
                                if((pair+round)%10==0) SoakBazaar(left,right,m);
                                else SoakTrade(left,right,m);
                            }
                            finally { market.Release(); }
                        }
                    }
                }).ToArray();
                try
                {
                    clock.Start(); start.SetResult(true);
                    // The extra bound permits final draining, not extra rounds.
                    Check(Task.WaitAll(workers,minutes*60000+180000),"soak bounded completion");
                    int remainder=(int)Math.Max(0,minutes*60000L-clock.ElapsedMilliseconds);
                    if(remainder>0) Thread.Sleep(remainder);
                    clock.Stop();
                    monitorStop.Cancel();
                    Check(monitor.Wait(10000),"soak monitor stopped");
                }
                finally
                {
                    stop.Cancel();
                    try
                    {
                        if(workers.Any(t=>!t.IsCompleted))
                            Check(Task.WaitAll(workers,180000),"soak outstanding operations drained");
                    }
                    finally
                    {
                        monitorStop.Cancel();
                        try { Check(monitor.Wait(10000),"soak monitor drained"); }
                        finally { DbInterception.Remove(commitTiming); DbInterception.Remove(commandTiming); DbInterception.Remove(commands); DbInterception.Remove(connections); }
                        Console.WriteLine("[SQL soak progress] minutes={0} pooled={1} checkpoints={2}/{3} trades={4} listings={5} purchases={6} collects={7}",
                            minutes,pooled,metrics.Sum(m=>m.Checkpoints),count*rounds,metrics.Sum(m=>m.Trade.Count),metrics.Sum(m=>m.Listing.Count),metrics.Sum(m=>m.Purchase.Count),metrics.Sum(m=>m.Recollect.Count));
                    }
                }
            }
            int checkpoints=metrics.Sum(m=>m.Checkpoints), trades=metrics.Sum(m=>m.Trade.Count), listings=metrics.Sum(m=>m.Listing.Count);
            int purchases=metrics.Sum(m=>m.Purchase.Count), collects=metrics.Sum(m=>m.Recollect.Count);
            int expectedTrades=0, expectedListings=0;
            for(int round=0;round<rounds;round++)
                for(int pair=0;pair<count/2;pair++)
                    if((pair+round)%10==0) expectedListings++;
                    else if((pair+round)%5==0) expectedTrades++;
            Equal(count*rounds,checkpoints,"all scheduled checkpoints committed");
            Equal(expectedTrades,trades,"all scheduled trades committed");
            Equal(expectedListings,listings,"all scheduled listings committed");
            Equal(listings,purchases,"every listing purchased");
            Equal(listings,collects,"every listing recollected");
            Equal(trades,Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.TradeOperation")),"trade ledger exact");
            Equal(listings,Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.BazaarListingOperation")),"listing ledger exact");
            Equal(purchases,Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.BazaarPurchaseOperation")),"purchase ledger exact");
            Equal(collects,Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.BazaarRecollectOperation")),"recollect ledger exact");
            Equal(0,Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.BazaarItem")),"no orphan listings");
            Equal(0,Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.ItemInstance WHERE Type=@type",new SqlParameter("@type",(byte)InventoryType.Bazaar))),"no orphan bazaar items");
            foreach(var player in players) VerifySoakPlayer(player,rows);
            Equal(gold+1000L*checkpoints-510L*listings,Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Gold)) FROM dbo.[Character]")),"soak gold faucet/sink conservation");
            Equal(bank,Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,GoldBank)) FROM dbo.[Character]")),"soak bank conservation");
            Equal(qty+checkpoints,Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Amount)) FROM dbo.ItemInstance")),"soak item faucet conservation");
            var after=CharacterDAO.ReadCheckpointPressure();
            Equal((long)checkpoints,after.Completed-before.Completed,"gate completed exact");
            Equal(0L,after.Failed-before.Failed,"no failed checkpoints");
            Equal(0,after.Active,"no active checkpoint remains");
            Equal(0,after.Waiting,"no pending checkpoint remains");
            int operations=checkpoints+trades+listings+purchases+collects;
            Check(commands.Total>0 && connections.OpenedCount>0,"EF command and connection observations");
            Console.WriteLine("[SQL soak] minutes={0} pooled={1} players={2} rounds={3} elapsed_s={4:F2} checkpoints={5} trades={6} listings={7} purchases={8} collects={9} total={10} tps={11:F2}",
                minutes,pooled,count,rounds,clock.Elapsed.TotalSeconds,checkpoints,trades,listings,purchases,collects,operations,operations/clock.Elapsed.TotalSeconds);
            Console.WriteLine("[SQL soak diagnostics] commands={0} commands_per_operation={1:F2} ef_opens={2} distinct_client_connection_ids={3} samples={4} max_blocked={5} max_sql_sessions={6} max_active={7} max_queued={8} attempts={9} increases={10} decreases={11}",
                commands.Total,commands.Total/(double)operations,connections.OpenedCount,connections.DistinctIds,samples,maxBlocked,maxSessions,maxActive,maxQueued,
                metrics.Sum(m=>m.Attempts),after.Increases-before.Increases,after.Decreases-before.Decreases);
            ReportSoakLatency("dispatch",metrics.SelectMany(m=>m.Dispatch));
            ReportSoakLatency("admission",metrics.SelectMany(m=>m.Admission));
            ReportSoakLatency("admission_resume",metrics.SelectMany(m=>m.Resume));
            ReportSoakLatency("context_open",metrics.SelectMany(m=>m.ContextOpen));
            ReportSoakLatency("sql_transaction",metrics.SelectMany(m=>m.SqlTransaction));
            ReportSoakLatency("transaction_attempts",metrics.SelectMany(m=>m.Transaction));
            ReportSoakLatency("service",metrics.SelectMany(m=>m.Service));
            ReportSoakLatency("submit_to_commit",metrics.SelectMany(m=>m.Submit));
            ReportSoakLatency("due_to_commit",metrics.SelectMany(m=>m.Due));
            ReportSoakLatency("trade",metrics.SelectMany(m=>m.Trade));
            ReportSoakLatency("listing",metrics.SelectMany(m=>m.Listing));
            ReportSoakLatency("purchase",metrics.SelectMany(m=>m.Purchase));
            ReportSoakLatency("recollect",metrics.SelectMany(m=>m.Recollect));
            ReportSoakTailCorrelation(metrics);
            commandTiming.Report(commands.Total);
            commitTiming.Report();
            ReportSoakPressureSamples(pressureSamples);
            Pass("mixed economy soak exact conservation "+minutes+" minutes pooled="+pooled);
        }
        finally
        {
            try { ReportCheckpointDiagnostics(); }
            finally { StopCheckpointDiagnostics(); SqlConnection.ClearAllPools(); }
        }
    }
}
