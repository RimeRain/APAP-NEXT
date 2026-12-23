using System.Security.Cryptography;
using System.Text;
using Apap.Core;

namespace Apap.Games.AzurPromilia;

internal static class PlaylistRoutes
{
    public static string PackageKey(string prefix, string relative)
    {
        var name = relative.Replace('/', Path.DirectorySeparatorChar);
        return prefix + "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..12];
    }

    // Use the same references on inspection, export and activation. A batch owns its ordered
    // lines, even when an older client left an unrelated routeId on the job.
    public static Job Bind(Job job, Func<string, string> bind) => job.Plugin switch
    {
        RoutePurpose.FarmShiny when job.Lines != null => job with { Lines = [.. job.Lines.Select(bind)] },
        RoutePurpose.Patrol or "farm" => job with { RouteId = bind(job.RouteId) },
        _ => job
    };

    public static Job Open(Job job, string packId) => Bind(job, id => Embedded(id)
        ? PackageKey("workshop-" + packId, id["routes/".Length..]) : id);

    private static bool Embedded(string id) => id.StartsWith("routes/", StringComparison.Ordinal);

    // A batch must stay on one map. A playlist may contain several independent batches.
    public static string Map(Job[] jobs, Func<string, Route> resolve, bool embeddedOnly = false)
    {
        HashSet<string> maps = [];
        foreach (var job in jobs)
        {
            string? map = null;
            foreach (string id in RoutePurpose.Named(job))
            {
                if (embeddedOnly && !Embedded(id)) continue;
                var route = resolve(id);
                if (!RoutePurpose.Accepts(route, job.Plugin)) throw new DataError("route.purpose");
                if (map != null && map != route.MapId) throw new DataError("error.job");
                map = route.MapId;
            }
            if (map != null) maps.Add(map);
        }
        return maps.Count == 1 ? maps.First() : "";
    }
}
