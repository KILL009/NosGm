using NosGm.Data;
using NosGm.Parser.Import;
using NosGm.Domain;
using NosGm.GameObject.Helpers;

internal static class CombatV3Scenarios
{
    internal static void Run()
    {
        var dedicated = new HashSet<MapInstanceType> {
            MapInstanceType.ArenaInstance, MapInstanceType.TalentArenaMapInstance,
            MapInstanceType.IceBreakerInstance, MapInstanceType.RainbowBattleInstance,
            MapInstanceType.PVPInstance, MapInstanceType.Act4Instance, MapInstanceType.CaligorInstance
        };
        // Enumerate every declared map kind, including the legacy enum alias.
        foreach (var map in Enum.GetValues<MapInstanceType>())
        {
            bool expected = dedicated.Contains(map);
            Check(CombatRules.IsDedicatedPvpInstance(map) == expected, "dedicated map " + map);
            foreach (bool pve in new[] { false, true })
            foreach (bool allow in new[] { false, true })
                Check(CombatRules.BlocksPlayerCombat(pve, allow, expected) ==
                    (pve && !(allow && expected)), "PvE policy gate " + map);
        }
        Check(!CombatRules.IsDedicatedPvpInstance((MapInstanceType)255), "unknown map");

        foreach (var row in new[] {
            (Shield:100.0, Cost:30, Remaining:70.0, Residual:0, Notify:1),
            (Shield:30.0, Cost:30, Remaining:0.0, Residual:0, Notify:1),
            (Shield:12.0, Cost:30, Remaining:0.0, Residual:18, Notify:1),
            (Shield:12.75, Cost:30, Remaining:0.0, Residual:18, Notify:1),
            (Shield:0.0, Cost:30, Remaining:0.0, Residual:30, Notify:0),
            (Shield:0.5, Cost:1, Remaining:0.0, Residual:1, Notify:1),
            (Shield:10.0, Cost:0, Remaining:10.0, Residual:0, Notify:1)
        })
        {
            double shield = row.Shield;
            int notifications = 0;
            int residual = CombatRules.AbsorbAdditionalResource(row.Cost, () => shield,
                value => shield = value, () => notifications++);
            Check(shield == row.Remaining && residual == row.Residual &&
                notifications == row.Notify, "shield arithmetic " + row);
        }

        double additionalHp = 40, additionalMp = 25;
        int hp = 100, mp = 80;
        int hpNotices = 0, mpNotices = 0;
        hp -= CombatRules.AbsorbAdditionalResource(15, () => additionalHp,
            value => additionalHp = value, () => hpNotices++);
        hp -= CombatRules.AbsorbAdditionalResource(40, () => additionalHp,
            value => additionalHp = value, () => hpNotices++);
        int cost = CombatRules.DiscountMp(60, 25);
        cost = CombatRules.AbsorbAdditionalResource(cost, () => additionalMp,
            value => additionalMp = value, () => mpNotices++);
        CombatRules.DebitMp(() => mp, value => mp = value, cost);
        Check(hp == 85 && mp == 60 && additionalHp == 0 && additionalMp == 0 &&
            hpNotices == 2 && mpNotices == 1, "composed shield and debit");
        ModernSpecialistGauge();
        ModernSpecialistImport();
        PinpointCritical();
        DragonKnightSharpness();
        DragonKnightCastLifecycle();
        DragonKnightArmour();
        SpecialistV6Observations();
        Console.WriteLine("[PASS] Combat v3 components: dedicated PvP map policy, HP/MP shield boundaries, notification count and composed resource consumption.");
    }

    private static void ModernSpecialistImport()
    {
        // Synthetic rows use the exact layout consumed by ImportSkills.
        // Compare ordinary values to legacy decoding, not guessed game effects.
        int cases = 0;
        for (int type = 118; type <= 123; type++)
        for (int index = 0; index <= 23; index++)
        for (int first = -32; first <= 32; first++)
        {
            string[] fields = {"", "BASIC", "0", type.ToString(), index.ToString(), first.ToString(), "-7", "11"};
            Check(ModernSkillBCardDecoder.TryDecode(fields, 1234, out var row), "modern row decoded");
            Check(row.SkillVNum == 1234 && row.Type == type &&
                row.SubType == (index + 1) * 10 + 1 + (first < 0 ? 1 : 0) &&
                row.FirstData == Math.Abs(first) / 4 && row.SecondData == -1 && row.ThirdData == 2 &&
                row.IsLevelScaled == (first % 4 != 0) && row.IsLevelDivided == (first % 4 == 2),
                "modern import legacy parity");
            cases++;
        }
        Check(ModernSkillBCardDecoder.TryDecode(new[]{"","BASIC","0","120","2",
            int.MinValue.ToString(),int.MaxValue.ToString(),int.MinValue.ToString()},1234,out var extreme)
            && extreme.FirstData == 536870912 && extreme.SecondData == 536870911 &&
            extreme.ThirdData == -536870912 && extreme.SubType == 32, "no Int16 or Int32 magnitude overflow");
        foreach (string type in new[]{"0","117","124","125","130","255"})
            Check(!ModernSkillBCardDecoder.TryDecode(new[]{"","BASIC","0",type,"0","8","0","0"},
                1234,out _), "legacy/SP12 decoder untouched");
        Check(ModernSkillBCardDecoder.ValidateRows(new[]{"\tVNUM\t1234",
            "\tBASIC\t0\t120\t1\t8\t0\t0","\tBASIC\t0\t124\t3\t8\t0\t0",
            "\tVNUM\t1235","\tBASIC\t0\t122\t2\t16\t0\t0"}) == 2, "preflight counts only modern rows");
        foreach (string[] bad in new[]{
            new[]{"\tBASIC\t0\t120\t0\t4\t0\t0"},
            new[]{"\tVNUM\t1234","\tBASIC\t0\t118"},
            new[]{"\tVNUM\t1234","\tBASIC\t0\t119\t25\t4\t0\t0"},
            new[]{"\tVNUM\t1234","\tBASIC\t0\t121\t-1\t4\t0\t0"},
            new[]{"\tVNUM\t1234","\tBASIC\t0\t122\t0\tbad\t0\t0"},
            new[]{"\tVNUM\t1234","\tBASIC\t0\t123\t0\t4\t2147483648\t0"},
            new[]{"\tVNUM\t1234","\tVNUM","\tBASIC\t0\t120\t0\t4\t0\t0"}
        })
        {
            bool rejected = false;
            try { ModernSkillBCardDecoder.ValidateRows(bad); }
            catch (FormatException ex) { rejected = ex.Message.Contains("Skill.dat line"); }
            Check(rejected, "malformed modern row rejected at preflight with line information");
        }
        Console.WriteLine($"[PASS] Modern specialist import: {cases} legacy parity cases, wide values, malformed rows and SP12 isolation.");
    }

    private static void DragonKnightArmour()
    {
        BCardDTO Row(short skill, int chance, int card) => new BCardDTO
        { SkillVNum=skill, Type=25, SubType=11, FirstData=chance, SecondData=card };
        Check(DragonKnightRules.IsArmourDebuffRow(Row(1726,50,1470),1726), "Lance Throw audited debuff");
        Check(DragonKnightRules.IsArmourDebuffRow(Row(1729,100,1471),1729), "Armour Demolition audited debuff");
        Check(!DragonKnightRules.IsArmourDebuffRow(Row(1726,100,1470),1726), "wrong probability");
        Check(!DragonKnightRules.IsArmourDebuffRow(Row(1729,100,1470),1729), "wrong card");
        Check(!DragonKnightRules.IsArmourDebuffRow(Row(1726,50,1470),1729), "wrong skill");
        var malformed = Row(1726,50,1470);
        malformed.CastType = 1;
        Check(!DragonKnightRules.IsArmourDebuffRow(malformed,1726), "delayed row excluded");
        malformed.CastType = 0;
        malformed.ThirdData = 1;
        Check(!DragonKnightRules.IsArmourDebuffRow(malformed,1726), "unexpected third data");
        for (int mode=0; mode<8; mode++)
        foreach (bool sp in new[] {false,true})
        foreach (int morph in new[] {0,45,46})
        foreach (int damage in new[] {0,1,100})
        foreach (int hp in new[] {0,1,100})
            Check(DragonKnightRules.CanApplyArmourDebuff(sp,morph,damage,mode,hp) ==
                (sp && morph==45 && damage>0 && (mode==0 || mode==3) && hp>0), "armour impact eligibility");
        Check(CombatRules.RollBelow(49,50) && !CombatRules.RollBelow(50,50) &&
            CombatRules.RollBelow(99,100), "original probability boundaries");
        Console.WriteLine("[PASS] Dragon Knight armour: audited rows, probability boundaries and 432 impact eligibility cases.");
    }

    private static void SpecialistV6Observations()
    {
        // Characterization, not a guess at the additional fully-pierced multiplier.
        foreach (int percent in new[] { 15, 25, 50 })
        foreach (bool pierced in new[] { false, true })
        foreach (bool fullyPierced in new[] { false, true })
            Check(DragonKnightRules.ApplyPinpointForArmour(100, percent, pierced, fullyPierced) ==
                (pierced || fullyPierced ? 100 + percent : 100), "one confirmed armour modifier");

        var counter = new SharpnessCounter();
        counter.Record(295, () => false, out _, out _);
        var ticket = counter.BeginCast(() => true);
        Check(counter.TryRecordCast(ticket, 40, () => true, () => true,
            out bool activated, out int before, out int after, out int credited, out int debited) &&
            activated && before == 295 && after == 50 && credited == 5 && debited == 250,
            "trace reports actual cap credit and provisional immediate debit");
        Check(!counter.TryRecordCast(ticket, 40, () => true, () => true,
            out activated, out before, out after, out credited, out debited) &&
            !activated && before == 50 && after == 50 && credited == 0 && debited == 0,
            "trace reports zero delta on duplicate cast");
        counter.Record(245, () => false, out _, out _);
        ticket = counter.BeginCast(() => true);
        Check(counter.TryRecordCast(ticket, 40, () => true, () => false,
            out activated, out before, out after, out credited, out debited) &&
            !activated && before == 295 && after == 300 && credited == 5 && debited == 0,
            "failed admission never charges");
        ticket = counter.BeginCast(() => true);
        Check(counter.TryRecordCast(ticket, 5, () => true, () => { counter.Reset(); return true; },
            out activated, out before, out after, out credited, out debited) &&
            activated && before == 300 && after == 0 && credited == 0 && debited == 0,
            "callback resets generation without a stale debit");

        var gate = new BlazeHoundTraceGate();
        long now = TimeSpan.TicksPerSecond * 10;
        var reason = BlazeHoundZeroReason.GodMode;
        Check(!gate.TryTake(1, null, reason, now, out var direction) &&
            direction == BlazeHoundDirection.None, "unrelated monsters never traced");
        Check(gate.TryTake(1045, null, reason, now, out direction) &&
            direction == BlazeHoundDirection.Attacker, "Blaze Hound attacks");
        Check(gate.TryTake(null, 1045, reason, now, out direction) &&
            direction == BlazeHoundDirection.Defender, "Blaze Hound receives attack");
        Check(gate.TryTake(1045, 1045, reason, now, out direction) &&
            direction == BlazeHoundDirection.Both, "both sides identified");
        Check(!gate.TryTake(1045, null, reason, now + TimeSpan.TicksPerSecond * 5 - 1, out _),
            "repeat reason throttled");
        Check(gate.TryTake(1045, null, reason, now + TimeSpan.TicksPerSecond * 5, out _),
            "exact interval permits new diagnostic");
        Check(gate.TryTake(1045, null, BlazeHoundZeroReason.RecentPvpRevive, now, out _),
            "different reason not hidden by throttle");
        int accepted = 0;
        Parallel.For(0, 128, _ =>
        {
            if (gate.TryTake(null, 1045, BlazeHoundZeroReason.AppliedNoHpConsumption, now, out var ignored))
                Interlocked.Increment(ref accepted);
        });
        Check(accepted == 1, "concurrent diagnostics bounded");
        Check(!gate.TryTake(1045, null, BlazeHoundZeroReason.Count, now, out _),
            "invalid diagnostic reason rejected");
        Console.WriteLine("[PASS] Specialist 6.0: armour coexistence, observed sharpness credit/debit and bidirectional bounded Blaze Hound diagnostics.");
    }

    private static void DragonKnightSharpness()
    {
        BCardDTO Row(short skill, byte type, byte subtype, int first, int second = 0) => new BCardDTO
        { SkillVNum = skill, Type = type, SubType = subtype, FirstData = first, SecondData = second };
        var gains = new[] { Row(1721,120,21,5), Row(1722,120,21,20), Row(1724,120,21,30),
            Row(1725,120,21,50), Row(1726,120,21,40), Row(1727,120,21,60) };
        foreach (var row in gains)
        {
            Check(DragonKnightRules.SharpnessGain(row.SkillVNum.Value, new[]{row,row}) == row.FirstData &&
                DragonKnightRules.IsSharpnessGainRow(row), "audited resource row, no duplicate gain");
        }
        Check(!DragonKnightRules.IsSharpnessGainRow(Row(1721,120,21,100)) &&
            !DragonKnightRules.IsSharpnessGainRow(Row(1744,120,31,10)), "unknown and gravity rows not covered");
        var cost = new BCardDTO { CardId = 1462, Type = 120, SubType = 22, FirstData = 250 };
        Check(DragonKnightRules.IsSharpnessCostRow(cost), "audited debit row");
        cost.CardId = 1463;
        Check(!DragonKnightRules.IsSharpnessCostRow(cost), "unrelated buff remains pending");
        foreach (var row in new[]{Row(1722,118,21,15),Row(1724,118,21,15),Row(1727,118,21,25),Row(1731,118,21,50)})
        {
            Check(DragonKnightRules.PinpointPercent(row.SkillVNum.Value,new[]{row,row})==row.FirstData &&
                DragonKnightRules.IsImplementedPinpointCalculation(row), "pinpoint direct row");
            Check(DragonKnightRules.ApplyPinpoint(1000,row.FirstData,true)==1000+10*row.FirstData &&
                DragonKnightRules.ApplyPinpoint(1000,row.FirstData,false)==1000, "pierced armour conditional damage");
        }
        Check(DragonKnightRules.IsImplementedPinpointCalculation(Row(1729,118,41,10,1462)) &&
            DragonKnightRules.IsImplementedPinpointCalculation(Row(1731,118,31,50,1462)), "critical classification");
        Check(!DragonKnightRules.IsImplementedPinpointCalculation(Row(1729,118,41,10,1463)) &&
            !DragonKnightRules.IsImplementedPinpointCalculation(Row(1724,118,21,99)) &&
            !DragonKnightRules.IsImplementedPinpointCalculation(new BCardDTO { CardId=1471,Type=118,SubType=12 }),
            "unverified shapes stay visible");
        Check(DragonKnightRules.IsConditionalWound(Row(1721,118,52,1462,1472)) &&
            !DragonKnightRules.IsConditionalWound(Row(1746,118,52,1469,66)), "wound isolation");
        Check(DragonKnightRules.ApplyPinpoint(int.MaxValue,50,true)==int.MaxValue &&
            DragonKnightRules.ApplyPinpoint(0,50,true)==0 &&
            DragonKnightRules.Accumulate(int.MaxValue,int.MaxValue)==300 &&
            DragonKnightRules.ConsumeSharpLance(int.MinValue)==0, "numeric boundaries");
        var counter = new SharpnessCounter();
        bool active = false;
        int activations = 0;
        bool Activate()
        {
            if (active) return false;
            active = true;
            activations++;
            return true;
        }
        for (int n=0;n<59;n++)
            Check(!counter.Record(5,Activate,out _,out int p) && p==(n+1)*5,"before threshold");
        Check(counter.Record(5,Activate,out int before,out int after) &&
            before==295 && after==50 && activations==1,"threshold and debit");
        System.Threading.Tasks.Parallel.For(0,1000,index=>counter.Record(5,Activate,out _,out _));
        Check(!counter.Record(0,Activate,out before,out after) && after==300 && activations==1,
            "concurrent casts cannot reactivate while buff active");
        active=false;
        Check(!counter.Record(0,()=>false,out before,out after) && after==300,"failed buff admission no debit");
        Check(counter.Record(5,Activate,out before,out after) && after==50 && activations==2,"next activation");
        counter.Reset();
        Check(!counter.Record(5,Activate,out before,out after) && before==0 && after==5,"specialist reset");
        Console.WriteLine("[PASS] Dragon Knight Sharpness: audited rows, conditional damage, boundary, rejected buff, concurrent gain/debit and reset.");
    }

    private static void DragonKnightCastLifecycle()
    {
        var state = new SharpnessCounter();
        var other = new SharpnessCounter();
        int morph = 45;
        bool useSp = true;
        bool Eligible() => useSp && morph == PinpointCriticalRules.DragonKnightMorph;
        bool NeverActivate() => false;
        bool Record(SharpnessCastTicket ticket, int gain = 5) =>
            state.TryRecordCast(ticket, gain, Eligible, NeverActivate, out _, out _, out _);

        var shared = state.BeginCast(Eligible);
        int accepted = 0;
        Parallel.For(0, 1000, _ =>
        {
            if (Record(shared)) Interlocked.Increment(ref accepted);
        });
        Check(accepted == 1, "one resource credit across concurrent AoE impacts");
        Check(!other.TryRecordCast(shared, 5, Eligible, NeverActivate, out _, out _, out _),
            "cast ticket cannot cross characters");
        var distinct = state.BeginCast(Eligible);
        Check(state.TryRecordCast(distinct, 5, Eligible, NeverActivate, out _, out int before, out int after) &&
            before == 5 && after == 10, "distinct accepted cast credits independently");

        var stale = state.BeginCast(Eligible);
        state.SetValue(ref useSp, false);
        Check(state.BeginCast(Eligible) == null, "no ticket outside specialist");
        state.SetValue(ref useSp, true);
        Check(!Record(stale), "old cast rejected after rapid unequip/re-equip");
        var staleMorph = state.BeginCast(Eligible);
        state.SetValue(ref morph, 46);
        state.SetValue(ref morph, 45);
        Check(!Record(staleMorph), "old cast rejected after morph ABA");

        var unchanged = state.BeginCast(Eligible);
        state.SetValue(ref morph, 45);
        Check(state.TryRecordCast(unchanged, 5, Eligible, NeverActivate, out _, out before, out after) &&
            before == 0 && after == 5, "real changes reset points; no-op assignments do not");

        // Race an in-flight admitted cast against two specialist transitions.
        // Either ordering is legal, but no old-generation points may survive.
        for (int n = 0; n < 200; n++)
        {
            state.Reset();
            var racing = state.BeginCast(Eligible);
            Parallel.Invoke(
                () => Record(racing, 60),
                () =>
                {
                    state.SetValue(ref useSp, false);
                    state.SetValue(ref useSp, true);
                });
            Check(!Record(racing), "raced cast cannot be replayed");
            var next = state.BeginCast(Eligible);
            Check(state.TryRecordCast(next, 5, Eligible, NeverActivate, out _, out before, out after) &&
                before == 0 && after == 5, "no stale points in the new generation");
        }
        Console.WriteLine("[PASS] Dragon Knight cast lifecycle: 1,000 shared impacts and 200 specialist transition races.");
    }

    private static void PinpointCritical()
    {
        // Three audited rows from the December 13 database export.
        BCardDTO Row(short skill, byte subtype, int value) => new BCardDTO {
            SkillVNum = skill, Type = 118, SubType = subtype, FirstData = value,
            SecondData = 1462
        };
        var rows = new[] { Row(1729,41,10), Row(1731,31,50), Row(1731,41,50) };
        int cases = 0;
        foreach (int morph in new[]{0,45,46,47,48,51,55,58})
        foreach (bool useSp in new[]{false,true})
        foreach (bool active in new[]{false,true})
        foreach (short skill in new short[]{0,1721,1729,1731,1951})
        {
            PinpointCriticalRules.GetBonuses(morph,useSp,skill,active,rows,out int chance,out int damage);
            bool eligible = morph == 45 && useSp && active;
            Check(chance == (eligible ? skill == 1729 ? 10 : skill == 1731 ? 50 : 0 : 0)
                && damage == (eligible && skill == 1731 ? 50 : 0), "conditional critical fixture");
            cases++;
        }
        var duplicate = Row(1731,41,50);
        var wrongBuff = Row(1731,41,100); wrongBuff.SecondData = 1470;
        var scaled = Row(1731,41,100); scaled.IsLevelScaled = true;
        var item = Row(1731,41,100); item.ItemVNum = 1;
        var invalid = Row(1731,31,int.MaxValue);
        PinpointCriticalRules.GetBonuses(45,true,1731,true,
            rows.Concat(new[]{duplicate,wrongBuff,scaled,item,invalid,null}),out int c,out int d);
        Check(c == 50 && d == 50, "duplicate/malformed/unrelated rows cannot amplify audited bonuses");
        PinpointCriticalRules.GetBonuses(45,true,1731,false,rows,out c,out d);
        Check(c == 0 && d == 0, "buff removal takes effect at next calculation");
        Check(PinpointCriticalRules.AddBonus(30,50)==80 &&
              PinpointCriticalRules.AddBonus(int.MaxValue,50)==int.MaxValue &&
              PinpointCriticalRules.AddBonus(30,0)==30,"bounded per-impact addition");
        Console.WriteLine($"[PASS] Pinpoint conditional critical: {cases} eligibility cases plus malformed and duplicate rows.");
    }

    private static void ModernSpecialistGauge()
    {
        // Compare the actual production helper with the legacy model over
        // every valid gauge/level and representative positive/negative costs.
        int cases = 0;
        for (int level = 0; level <= 3; level++)
        for (int gauge = 0; gauge < 100; gauge++)
        for (int delta = -350; delta <= 350; delta++)
        {
            int expectedLevel = level;
            int expectedGauge = Math.Max(0, gauge + delta);
            while (expectedGauge >= 100 && expectedLevel < 3)
            {
                expectedGauge -= 100;
                expectedLevel++;
            }
            if (expectedLevel == 3) expectedGauge = 0;
            ModernSpecialistRules.AdvanceGauge(gauge, level, delta, out int actualGauge, out int actualLevel);
            Check(actualGauge == expectedGauge && actualLevel == expectedLevel, "legacy specialist gauge parity");
            cases++;
        }

        ModernSpecialistRules.AdvanceGauge(99, 0, int.MaxValue, out int extremeGauge, out int extremeLevel);
        Check(extremeGauge == 0 && extremeLevel == 3, "large positive gauge cannot wrap");
        ModernSpecialistRules.AdvanceGauge(99, 1, long.MinValue, out extremeGauge, out extremeLevel);
        Check(extremeGauge == 0 && extremeLevel == 1, "large negative gauge cannot demote");
        ModernSpecialistRules.AdvanceGauge(0, 0, Math.Abs((long)int.MinValue), out extremeGauge, out extremeLevel);
        Check(extremeGauge == 0 && extremeLevel == 3, "minimum Int32 magnitude");
        ModernSpecialistRules.AdvanceGauge(99, 0, long.MaxValue, out extremeGauge, out extremeLevel);
        Check(extremeGauge == 0 && extremeLevel == 3, "maximum Int64 delta");
        Check(ModernSpecialistRules.DurationSeconds(0) == 0 &&
            ModernSpecialistRules.DurationSeconds(1) == 60 &&
            ModernSpecialistRules.DurationSeconds(2) == 40 &&
            ModernSpecialistRules.DurationSeconds(3) == 15, "existing synchronization durations");

        foreach (var type in new[] { BCardType.CardType.TokenGauge, BCardType.CardType.TokenSpecialistEffects,
            BCardType.CardType.DimensionalSynchronization, BCardType.CardType.UseResourcePoints })
        for (int subtype = 0; subtype <= byte.MaxValue; subtype++)
        {
            bool expected = type == BCardType.CardType.TokenGauge ? subtype == 41 || subtype == 42
                : type == BCardType.CardType.TokenSpecialistEffects ? subtype == 31
                : type == BCardType.CardType.DimensionalSynchronization &&
                    (subtype == 21 || subtype == 31 || subtype == 41 || subtype == 51 || subtype == 52);
            Check(ModernSpecialistRules.HasHandledSubtype(type, (byte)subtype) == expected,
                "modern subtype coverage " + type + "/" + subtype);
        }
        Console.WriteLine($"[PASS] Specialist gauge: {cases} legacy parity cases, extreme deltas, level durations and 1024 subtype classifications.");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Combat v3 scenario failed: " + name);
    }
}
