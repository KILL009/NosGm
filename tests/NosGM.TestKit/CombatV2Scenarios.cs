using Game.Configuration.BCards;
using NosGm.Domain;
using NosGm.GameObject.Helpers;
using static NosGm.Domain.BCardType;

internal static class CombatV2Scenarios
{
    internal static void Run()
    {
        Elements();
        ChancesAndMp();
        ExpirationAndDispatch();
        Console.WriteLine("[PASS] Combat v2: 25 elemental matchups, resistance/truncation boundaries, 600 fixed rolls, MP debit and periodic reduction, manual buff expiration/cancellation, classifier and BCard dispatch.");
    }

    private static void Elements()
    {
        double[,] expected = {
            {0,0,0,0,0}, {1.3,1,2,1,1.5}, {1.3,2,1,1.5,1},
            {1.3,1.5,1,1,3}, {1.3,1,1.5,3,1}
        };
        for (short a = 0; a < 5; a++)
        for (short d = 0; d < 5; d++)
            Check(CombatRules.ElementMultiplier(a,d) == expected[a,d], $"element {a}/{d}");
        Check(CombatRules.ElementMultiplier(5,1) == 0 && CombatRules.ElementMultiplier(1,-1) == 0, "unknown element");
        Equal(60, CombatRules.FairyDamage(100,30), "fairy 30 percent");
        Equal(50, CombatRules.FairyDamage(101,25), "fairy truncation");
        foreach (var row in new[] {(Resistance:-50, Damage:300),(Resistance:0,Damage:200),
            (Resistance:25,Damage:150),(Resistance:50,Damage:100),(Resistance:100,Damage:0),
            (Resistance:150,Damage:0)})
            Equal(row.Damage, CombatRules.ElementDamage(40,60,2,row.Resistance,1,1), "resistance " + row.Resistance);
        // 17*1.5 -> 25; 25*.75 -> 18; 18*1.2 -> 21; 21*1.1 -> 23.
        Equal(23, CombatRules.ElementDamage(7,10,1.5,25,1.2,1.1), "stage truncation");
        Equal(0, CombatRules.ElementDamage(40,60,0,-50,1,1), "neutral attack");
    }

    private static void ChancesAndMp()
    {
        foreach (int chance in new[] {-1,0,1,25,97,100})
        {
            int successes = Enumerable.Range(0,100).Count(roll => CombatRules.RollBelow(roll,chance));
            Equal(Math.Clamp(chance,0,100), successes, "chance " + chance);
        }
        Equal(12, CombatRules.BuffChance(0,12), "fallback chance");
        Equal(5, CombatRules.BuffChance(5,12), "explicit chance");
        Equal(-1, CombatRules.BuffChance(-1,12), "negative explicit chance");
        Equal(99, CombatRules.AntiDebuffChance(99), "uncapped resistance");
        Equal(97, CombatRules.AntiDebuffChance(100), "legacy resistance cap");
        Equal(97, CombatRules.AntiDebuffChance(150), "over cap");
        Equal(75, CombatRules.DiscountMp(101,25), "MP truncation");
        Equal(0, CombatRules.DiscountMp(80,100), "free MP");
        Equal(80, CombatRules.DiscountMp(80,0), "no reduction");
        Equal(0, CombatRules.DiscountMp(80,125), "over 100 percent cannot credit mana");
        Equal(80, CombatRules.DiscountMp(80,-20), "invalid negative equipment discount");
        Equal(0, CombatRules.DiscountMp(-80,25), "negative cost cannot credit mana");
        Equal(40000, CombatRules.DiscountMp(40000,0), "wide MP cost without Int16 wrap");
        Equal(30000, CombatRules.DiscountMp(40000,25), "wide discounted cost");
        Equal(int.MaxValue, CombatRules.DiscountMp(int.MaxValue,0), "Int32 cost boundary");
        foreach (int amount in new[] {0,1,101,32767,32768,40000,int.MaxValue})
        {
            int previous = amount;
            for (int discount = -10; discount <= 110; discount++)
            {
                int cost = CombatRules.DiscountMp(amount,discount);
                Check(cost >= 0 && cost <= amount && cost <= previous, "bounded monotone MP discount");
                previous = cost;
            }
        }
        int protectedMp = 100;
        double protectedShield = 50;
        int boundedCost = CombatRules.DiscountMp(80,150);
        boundedCost = CombatRules.AbsorbAdditionalResource(boundedCost, () => protectedShield,
            value => protectedShield = value, () => {});
        CombatRules.DebitMp(() => protectedMp, value => protectedMp = value, boundedCost);
        Check(protectedMp == 100 && protectedShield == 50, "overdiscount cannot generate MP or shield");
        foreach (var row in new[] {(Mp:100,Cost:75,End:25),(Mp:75,Cost:75,End:0),
            (Mp:10,Cost:75,End:0),(Mp:10,Cost:0,End:10)})
        {
            int mp = row.Mp;
            var writes = new List<int>();
            CombatRules.DebitMp(() => mp, value => {mp=value; writes.Add(value);}, row.Cost);
            Equal(row.End,mp,"MP debit");
            Check(writes.SequenceEqual(row.Mp < row.Cost ? new[]{row.Mp-row.Cost,0} : new[]{row.Mp-row.Cost}),"legacy write order");
        }
        int bonus=30;
        Check(CombatRules.ReduceMpEffect(100,ref bonus,out int next) && next==70 && bonus==30,"MPReduced normal");
        Check(CombatRules.ReduceMpEffect(12,ref bonus,out next) && next==1 && bonus==11,"MPReduced floor");
        Check(!CombatRules.ReduceMpEffect(1,ref bonus,out next) && next==1 && bonus==11,"MPReduced at floor");
        Check(CombatRules.ReduceMpEffect(50,ref bonus,out next) && next==39,"periodic adjusted bonus");
    }

    private static void ExpirationAndDispatch()
    {
        BCardPipelineMonitor.Reset();
        try
        {
            Check(BCardExecutionClassifier.GetKind(CardType.ElementResistance,11)==BCardExecutionKind.PassiveCalculation,"passive resistance");
            Check(BCardExecutionClassifier.GetKind(CardType.AttackPower,11)==BCardExecutionKind.Hybrid,"hybrid attack");
            Check(BCardExecutionClassifier.GetKind(CardType.Buff,11)==BCardExecutionKind.Executable,"buff executable");
            Check(BCardExecutionClassifier.GetKind(CardType.SpecialDamageAndExplosions,21)==BCardExecutionKind.PassiveCalculation &&
                BCardExecutionClassifier.GetKind(CardType.SpecialDamageAndExplosions,31)==BCardExecutionKind.PassiveCalculation &&
                BCardExecutionClassifier.GetKind(CardType.SpecialDamageAndExplosions,12)==BCardExecutionKind.Executable,"type29 shapes");
            Check(BCardDispatch.SkipMissingPassive(CardType.ElementResistance,11),"skip missing passive");
            Check(!BCardDispatch.SkipMissingPassive(CardType.Buff,11) &&
                !BCardDispatch.SkipMissingPassive(CardType.AttackPower,11),"do not skip missing executable/hybrid");

            var clock=new ManualScheduler();
            var active=new HashSet<short>();
            var order=new List<string>();
            var errors=new List<Exception>();
            // Synthetic entity state, real dispatcher, chance and expiration
            // callback sequence. No game singleton or real Rx timer is loaded.
            void Apply(short id)
            {
                if (!CombatRules.RollBelow(24,25)) return;
                active.Add(id);
                order.Add("apply:"+id);
            }
            BCardDispatch.Execute<short>(Apply,100,errors.Add);
            using var timer=BuffExpiration.Schedule(10,clock.Schedule,() =>
                BuffExpiration.Execute(100,0,() => {active.Remove(100); order.Add("remove:100");},
                    () => {if(CombatRules.RollBelow(24,25)) Apply(101);}));
            clock.Advance(999);
            Check(active.SetEquals(new short[]{100}),"before expiry");
            clock.Advance(1);
            Check(active.SetEquals(new short[]{101}),"expiry and timeout replacement");
            clock.Advance(1);
            Check(order.SequenceEqual(new[]{"apply:100","remove:100","apply:101"}),"once and ordered");
            using var cancelled=BuffExpiration.Schedule(1,clock.Schedule,()=>order.Add("cancelled"));
            cancelled.Dispose();
            clock.Advance(100);
            BuffExpiration.Execute(0,0,()=>order.Add("zero"),()=>order.Add("zero followup"));
            BuffExpiration.Execute(102,5,()=>order.Add("amulet"),()=>order.Add("amulet followup"));
            Equal(3,order.Count,"cancelled/guarded expiration");
            var fault=new InvalidOperationException("synthetic handler fault");
            BCardDispatch.Execute<short>(_=>throw fault,102,errors.Add);
            Check(errors.Count==1 && ReferenceEquals(errors[0],fault),"handler failure forwarded");
            var counts=BCardPipelineMonitor.Capture();
            Equal(1,counts.Executed,"executed");
            Equal(1,counts.PassiveSkipped,"passive");
            Equal(1,counts.HandlerFailures,"failed");
            Equal(0,counts.Missing,"no direct missing registry records");
        }
        finally {BCardPipelineMonitor.Reset();}
    }

    private sealed class ManualScheduler
    {
        private long now;
        private readonly List<Entry> entries=new();
        internal IDisposable Schedule(TimeSpan delay, Action callback)
        {
            var item=new Entry(now+delay.Ticks,callback);
            entries.Add(item);
            return item;
        }
        internal void Advance(int milliseconds)
        {
            now+=TimeSpan.FromMilliseconds(milliseconds).Ticks;
            foreach(var item in entries.Where(x=>!x.Cancelled && x.Due<=now).OrderBy(x=>x.Due).ToArray())
            {
                item.Dispose();
                item.Callback();
            }
        }
        private sealed class Entry(long due,Action callback):IDisposable
        {
            internal long Due {get;}=due;
            internal Action Callback {get;}=callback;
            internal bool Cancelled {get;private set;}
            public void Dispose()=>Cancelled=true;
        }
    }
    private static void Equal(long expected,long actual,string name) =>
        Check(expected==actual,name+": expected "+expected+", got "+actual);
    private static void Check(bool condition,string name)
    {
        if(!condition) throw new InvalidOperationException("Combat v2 scenario failed: "+name);
    }
}
