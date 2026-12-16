using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void PartyRotation()
    {
        Check(PatrolRotation.NormalizeKeys(" 4，1, 1\u30002 0,X") == "4,1,2", "ordered valid party slots");
        Check(PatrolRotation.NormalizeKeys("1,1") == "1,2,3", "single slot cannot rotate");
        Check(PatrolRotation.NormalizeSeconds(.1) == 1.8 && PatrolRotation.NormalizeSeconds(20) == 12,
            "rotation interval limits");
    }
}
