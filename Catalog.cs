using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.NasImport;

internal sealed class Catalog(IProviderManager manager, CancellationToken token)
{
    static string Key(string value) => Regex.Replace(value.Normalize(NormalizationForm.FormD)
        .ToLowerInvariant().Replace("&", "and"), @"[^\p{L}\p{N}]", "");

    static MatchInfo Describe(BaseItem item, string id) => new(item.Name, id,
        item.Genres.Any(g => Key(g) == "animation"),
        item.OriginalLanguage == "ja" || item.ProductionLocations.Any(x => x is "Japan" or "Japon" or "JP"),
        item.ProductionYear);

    public Task<MatchInfo?> Find(Search q) => q.Series
        ? Lookup<Series,SeriesInfo>(q, new Series())
        : Lookup<Movie,MovieInfo>(q, new Movie());

    async Task<MatchInfo?> Lookup<T,U>(Search q, T entity)
        where T : BaseItem, IHasLookupInfo<U> where U : ItemLookupInfo, new()
    {
        var provider = manager.GetMetadataProviders<T>(entity, new(), true)
            .OfType<IRemoteMetadataProvider<T,U>>().FirstOrDefault(p=>p.Name=="TheMovieDb")
            ?? throw new IOException("Fournisseur TMDb introuvable dans Jellyfin.");
        U Info() => new() { Name = q.Title, Year = q.Year, MetadataLanguage = "fr", MetadataCountryCode = "FR" };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            if (q.OverrideId != null)
            {
                var manual = new U { MetadataLanguage = "fr", MetadataCountryCode = "FR" };
                manual.ProviderIds["Tmdb"] = q.OverrideId;
                var response = await provider.GetMetadata(manual, limit.Token);
                var selected = response.Item;
                if (!response.HasMetadata || selected == null || selected.ProviderIds.GetValueOrDefault("Tmdb") != q.OverrideId
                    || string.IsNullOrWhiteSpace(selected.Name) || selected.Genres.Length == 0
                    || (!q.Series && selected.ProductionYear is not (>= 1000 and <= 9999))) return null;
                return Describe(selected, q.OverrideId);
            }
            var results = await provider.GetSearchResults(Info(), limit.Token);
            var ids = results.Where(x => q.Year == null || x.ProductionYear == q.Year)
                .Select(x => x.ProviderIds.GetValueOrDefault("Tmdb"))
                .Where(x => int.TryParse(x,out var n) && n > 0).Distinct().Take(5).ToArray();
            if (ids.Length > 4) return null;
            MatchInfo? found = null;
            foreach (var id in ids)
            {
                var info = Info();
                info.ProviderIds["Tmdb"] = id!;
                var details = await provider.GetMetadata(info, limit.Token);
                var item = details.Item;
                if (!details.HasMetadata || item == null || string.IsNullOrWhiteSpace(item.Name)) return null;
                if (q.Year != null && item.ProductionYear != q.Year) continue;
                if (Key(q.Title) != Key(item.Name) && Key(q.Title) != Key(item.OriginalTitle ?? "")) continue;
                if (found != null || item.Genres.Length == 0) return null;
                found = Describe(item, id!);
            }
            return found;
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            throw new IOException($"Recherche TMDb impossible pour « {q.Title} » ({ex.GetType().Name}). Réessayez ou désactivez TMDb.", ex);
        }
    }
}
