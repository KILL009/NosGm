using NosGm.Core;
using NosGm.Domain;
using NosGm.GameObject.Helpers;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;

namespace Game.Configuration.BCards
{
    public static class BCardPlugin
    {
        public static void Enable()
        {
            var stopWatch = Stopwatch.StartNew();
            Assembly assembly = typeof(IBCardHandler).Assembly;
            Type[] assemblyTypes = GetLoadableTypes(assembly);
            List<Type> handlerTypes = assemblyTypes
                .Where(type => type != null &&
                               type.IsClass &&
                               !type.IsAbstract &&
                               typeof(IBCardHandler).IsAssignableFrom(type))
                .OrderBy(type => type.FullName, StringComparer.Ordinal)
                .ToList();

            int registered = 0;
            int duplicates = 0;
            int failed = 0;

            foreach (Type handlerType in handlerTypes)
            {
                try
                {
                    if (!(Activator.CreateInstance(handlerType) is IBCardHandler instance))
                    {
                        failed++;
                        Logger.Error($"[BCARD_REGISTRY_FAILED] Handler={handlerType.FullName} Reason=ActivatorReturnedNull");
                        continue;
                    }

                    if (PluginFacility.TryAddBCardHandler(instance, instance.Execute, out string existingHandler))
                    {
                        registered++;
                        continue;
                    }

                    duplicates++;
                    Logger.Warn(
                        $"[BCARD_REGISTRY_DUPLICATE] Type={(byte)instance.ActionType} Name={instance.ActionType} " +
                        $"Ignored={handlerType.FullName} Registered={existingHandler ?? "unknown"}");
                }
                catch (Exception exception)
                {
                    failed++;
                    Logger.Error($"[BCARD_REGISTRY_FAILED] Handler={handlerType.FullName}", exception);
                }
            }

            stopWatch.Stop();
            string registeredTypes = string.Join(", ",
                PluginFacility.RegisteredBCardHandlers
                    .OrderBy(pair => (byte)pair.Key)
                    .Select(pair => $"{(byte)pair.Key}:{pair.Key}={pair.Value}"));

            Logger.Info(
                $"[BCARD_REGISTRY] Assembly={assembly.GetName().Name} Location={assembly.Location} " +
                $"Discovered={handlerTypes.Count} Registered={registered} Duplicates={duplicates} " +
                $"Failed={failed} ElapsedMs={stopWatch.ElapsedMilliseconds}");
            Logger.Info($"[BCARD_REGISTRY_TYPES] {registeredTypes}");
        }

        private static Type[] GetLoadableTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException exception)
            {
                foreach (Exception loaderException in exception.LoaderExceptions.Where(item => item != null))
                {
                    Logger.Error(
                        $"[BCARD_REGISTRY_TYPELOAD_FAILED] Assembly={assembly.GetName().Name} " +
                        $"Reason={loaderException.GetType().Name}: {loaderException.Message}");
                }

                return exception.Types.Where(type => type != null).ToArray();
            }
        }
    }

    /// <summary>
    /// Keeps unsupported modern specialist rules observable without flooding the production log.
    /// The authoritative SP10-SP12 handlers live in SESpecialistHandler.cs.
    /// </summary>
    internal static class ModernSpecialistPendingRules
    {
        private static readonly HashSet<string> Seen = new HashSet<string>();
        private static readonly object SyncRoot = new object();

        public static void Log(BCardEvent evnt, string family)
        {
            if (evnt?.BCard == null)
            {
                return;
            }

            string key = string.Join(":",
                (byte)evnt.BCard.Type,
                evnt.BCard.SubType,
                evnt.BCard.SkillVNum?.ToString() ?? "-",
                evnt.BCard.CardId?.ToString() ?? "-",
                evnt.BCard.BCardId);

            lock (SyncRoot)
            {
                if (!Seen.Add(key))
                {
                    return;
                }
            }

            Logger.Warn(
                $"[SP_MODERN_RULE_PENDING] Family={family} Type={evnt.BCard.Type} " +
                $"SubType={evnt.BCard.SubType} SkillVNum={evnt.BCard.SkillVNum?.ToString() ?? "-"} " +
                $"CardId={evnt.BCard.CardId?.ToString() ?? "-"} BCardId={evnt.BCard.BCardId} " +
                $"FirstData={evnt.FirstData} SecondData={evnt.BCard.SecondData} " +
                $"ThirdData={evnt.BCard.ThirdData} Duration={evnt.Duration}");
        }
    }
    // Independent state: SP12 synchronization remains untouched.
    public static class SharpnessRuntime
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<global::NosGm.GameObject.Character, SharpnessCounter>
            States = new System.Runtime.CompilerServices.ConditionalWeakTable<global::NosGm.GameObject.Character, SharpnessCounter>();

        private static readonly bool Trace = string.Equals(
            Environment.GetEnvironmentVariable("NOSGM_SP_TRACE"), "1", StringComparison.Ordinal);

        private static SharpnessCounter State(global::NosGm.GameObject.Character character) =>
            States.GetValue(character, _ => new SharpnessCounter());

        internal static void SetMorph(global::NosGm.GameObject.Character character, ref int field, int value) =>
            State(character).SetValue(ref field, value);

        internal static void SetUseSp(global::NosGm.GameObject.Character character, ref bool field, bool value) =>
            State(character).SetValue(ref field, value);

        private static bool Eligible(global::NosGm.GameObject.Character character) =>
            character.UseSp && character.Morph == PinpointCriticalRules.DragonKnightMorph &&
            !character.IsDisposed && character.Hp > 0;

        public static SharpnessCastTicket BeginCast(global::NosGm.GameObject.Character character)
        {
            if (character == null) return null;
            return State(character).BeginCast(() => Eligible(character));
        }

        // Called at accepted cast sites with the same ticket, not per target.
        public static void RecordCast(global::NosGm.GameObject.Character character,
            global::NosGm.GameObject.Skill skill, SharpnessCastTicket ticket)
        {
            if (character == null || skill == null || ticket == null) return;
            int gain = DragonKnightRules.SharpnessGain(skill.SkillVNum, skill.BCards);
            if (gain == 0) return;

            var entity = character.BattleEntity;
            if (entity == null) return;
            bool accepted = State(character).TryRecordCast(ticket, gain,
                () => Eligible(character) && entity.MapInstance != null,
                () =>
                {
                    if (entity.HasBuff(PinpointCriticalRules.SharpLance)) return false;
                    var buff = new global::NosGm.GameObject.Buff(PinpointCriticalRules.SharpLance, character.Level);
                    if (buff.Card?.BCards == null || !buff.Card.BCards.Any(DragonKnightRules.IsSharpnessCostRow))
                        return false;
                    entity.AddBuff(buff, entity);
                    return entity.HasBuff(PinpointCriticalRules.SharpLance);
                }, out bool activated, out int before, out int after, out int credited, out int debited);

            if (accepted && (Trace || activated))
                Logger.Info($"[SP_SHARPNESS] Skill={skill.SkillVNum} Before={before} Gain={gain} Credited={credited} Debited={debited} After={after} SharpLanceActivated={activated} DebitPolicy=ImmediateProvisional");
        }
    }

}
