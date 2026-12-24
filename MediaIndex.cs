using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.NasImport;

// Index limité à un aperçu. La confirmation reconstruit cet index.
internal sealed class MediaIndex
{
    static readonly Regex Tag = new(@"\[tmdbid-(\d+)\]", RegexOptions.IgnoreCase);
    static readonly Regex Season = new(@"^(?:saison|season|s)[ ._-]*0*(\d{1,2})$", RegexOptions.IgnoreCase);
    static readonly Regex Code = new(@"(?i)(?<![a-z0-9])S(\d{1,2})E(\d{1,3})(?!\d)");
    static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    readonly Dictionary<string,List<string>> folders = new();
    readonly Dictionary<string,string[]> indexed = new();
    readonly Dictionary<string,string[]> videos = new(Paths);
    readonly Func<bool,string,IEnumerable<string>>? lookup;
    readonly string[] films;
    readonly string shows;

    public MediaIndex(string movies, string shows, string anime, string cartoons, Func<bool,string,IEnumerable<string>>? lookup)
    {
        this.lookup = lookup;
        this.shows = Path.TrimEndingDirectorySeparator(Path.GetFullPath(shows));
        films = new[]{movies,anime,cartoons}.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))).ToArray();
        foreach (var root in films.Append(this.shows))
        {
            Importer.CheckPath(root);
            foreach (var dir in Directory.EnumerateDirectories(root, "*", new EnumerationOptions { IgnoreInaccessible = false }))
            {
                foreach (Match tag in Tag.Matches(Path.GetFileName(dir)))
                {
                    var key = (root == this.shows ? "tv/" : "movie/") + tag.Groups[1].Value;
                    if (!folders.TryGetValue(key, out var list)) folders[key] = list = [];
                    list.Add(dir);
                }
            }
        }
    }

    string[] Videos(string folder)
    {
        if (!videos.TryGetValue(folder, out var files))
        {
            Importer.CheckPath(folder);
            files = Directory.EnumerateFiles(folder).Where(p => Importer.Video.IsMatch(Path.GetExtension(p))).ToArray();
            videos[folder] = files;
        }
        return files;
    }

    static (int Season,int Number)? Episode(string path)
    {
        var match = Code.Matches(Path.GetFileNameWithoutExtension(path)).LastOrDefault();
        return match == null ? null : (int.Parse(match.Groups[1].Value),int.Parse(match.Groups[2].Value));
    }

    public static string Key(Entry row) => row.Tmdb switch
    {
        null => "path:" + row.Target,
        var id when id.StartsWith("tv/") => id + "/" + Episode(row.Source),
        var id => id
    };

    bool InFilmLibrary(string path) => films.Any(root => {
        var relative = Path.GetRelativePath(root,path);
        return !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar,StringComparison.Ordinal);
    });

    public Entry Resolve(Entry row, string legacy)
    {
        var key = row.Tmdb!;
        var series = key.StartsWith("tv/");
        var id = key.Split('/')[1];
        var planned = row.Target!;
        Entry Block(string reason) => row with { Target = null, Status = reason };
        Entry Destination(string path)
        {
            Importer.CheckPath(path);
            return row with { Target = path, Status = Path.Exists(path) ? "Déjà présent" : "Prêt" };
        }
        if (!indexed.TryGetValue(key, out var hits))
        {
            hits = (lookup?.Invoke(series,id) ?? []).Where(Path.IsPathFullyQualified)
                .Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)))
                .Where(p => series ? Paths.Equals(Path.GetDirectoryName(p),shows) && Directory.Exists(p)
                    : InFilmLibrary(p) && File.Exists(p))
                .Distinct(Paths).ToArray();
            indexed[key] = hits;
        }
        var dirs = new HashSet<string>(folders.GetValueOrDefault(key) ?? [],Paths);
        if (series) dirs.UnionWith(hits);
        if (dirs.Count > 1 || hits.Length > 1) return Block("Plusieurs emplacements TMDb");
        var dir = dirs.SingleOrDefault();
        if (dir != null)
        {
            Importer.CheckPath(dir);
            if (Tag.Matches(Path.GetFileName(dir)).Any(m => m.Groups[1].Value != id))
                return Block("Identifiants TMDb contradictoires");
        }
        if (!series)
        {
            if (hits.Length == 1)
            {
                if (dir != null && !Paths.Equals(Path.GetDirectoryName(hits[0]),dir))
                    return Block("Plusieurs emplacements TMDb");
                return Destination(hits[0]);
            }
            if (dir != null)
            {
                var files = Videos(dir).Where(p => !Regex.IsMatch(Path.GetFileNameWithoutExtension(p),
                    @"(?i)(?:^|[ ._-])(trailer|sample|bonus|extras?|featurette|interview|behindthescenes)$")).ToArray();
                if (files.Length > 1) return Block("Plusieurs versions du film");
                return Destination(files.SingleOrDefault() ?? Path.Combine(dir,Path.GetFileName(planned)));
            }
        }
        else if (dir != null)
        {
            var episode = Episode(planned)!.Value;
            var seasons = Directory.EnumerateDirectories(dir).Where(p => {
                var m = Season.Match(Path.GetFileName(p));
                return m.Success && int.Parse(m.Groups[1].Value) == episode.Season;
            }).ToArray();
            if (seasons.Length > 1) return Block("Plusieurs dossiers pour cette saison");
            var matches = seasons.Append(dir).SelectMany(Videos).Where(p => Episode(p) == episode).ToArray();
            if (matches.Length > 1) return Block("Plusieurs versions de cet épisode");
            var season = seasons.SingleOrDefault() ?? Path.Combine(dir,$"Saison {episode.Season:00}");
            return Destination(matches.SingleOrDefault() ?? Path.Combine(season,Path.GetFileName(planned)));
        }
        Importer.CheckPath(legacy);
        return Destination(File.Exists(legacy) ? legacy : planned);
    }
}
