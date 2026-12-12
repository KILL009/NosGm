using System;
using NosGm.Domain;

namespace Game.Configuration.BCards
{
    internal static class BCardDispatch
    {
        // Only called after the registry lookup failed, as before.
        internal static bool SkipMissingPassive(BCardType.CardType type, byte subtype)
        {
            if (!BCardExecutionClassifier.IsPassiveCalculationOnly(type, subtype)) return false;
            BCardPipelineMonitor.RecordPassiveSkipped();
            return true;
        }

        internal static void Execute<T>(Action<T> handler, T evnt, Action<Exception> onFailure)
        {
            try
            {
                handler(evnt);
                BCardPipelineMonitor.RecordExecuted();
            }
            catch (Exception exception)
            {
                BCardPipelineMonitor.RecordHandlerFailure();
                onFailure(exception);
            }
        }
    }
}
