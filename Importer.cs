using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

namespace Jellyfin.Plugin.NasImport;

public record Entry(string Source, string? Target, string Status, long Size, long Modified, string? Category = null, string? Tmdb = null, string? Method = null, string? SeriesTitle = null);
public record Search(string Title, int? Year, bool Series, string? OverrideId = null);
public record MatchInfo(string Title, string Id, bool Animated, bool Japanese, int? Year = null);
public static class Importer
{
    static readonly Regex Episode = new(@"^(.+?)\s+S(\d{1,2})E(\d{1,3})(?:\s.*)?$", RegexOptions.IgnoreCase);
    static readonly Regex Movie = new(@"^(.+?)\s+\(?(19\d\d|20\d\d)\)?(?:\s.*)?$");
    internal static readonly Regex Video = new(@"^\.(mkv|mp4|avi|m4v|mov|ts|webm|mpg|mpeg)$", RegexOptions.IgnoreCase);

    public static string? Destination(string file, string movies, string shows)
    {
        var name = Regex.Replace(Path.GetFileNameWithoutExtension(file), @"[._\s]+", " ").Trim();
        var ext = Path.GetExtension(file).ToLowerInvariant();
        var ep = Episode.Match(name);
        if (!ep.Success && Regex.IsMatch(name, @"(?i)\bS\d|(\d+x\d+)|\b(saison|season|episode|épisode)\b")) return null;
        var match = ep.Success ? ep : Movie.Match(name);
        if (!match.Success) return null;
        var title = Regex.Replace(match.Groups[1].Value, @"[<>:""/\\|?*\p{Cc}]", " ").Trim(' ', '-', '.');
        if (title.Length == 0) return null;
        if (ep.Success)
        {
            if (Regex.IsMatch(name, @"(?i)E\d+\s+-?\s*E?\d{1,3}\b|E\d+.*\bS\d+E")) return null;
            int season = int.Parse(ep.Groups[2].Value), number = int.Parse(ep.Groups[3].Value);
            return Path.Combine(shows, title, $"Saison {season:00}", $"{title} - S{season:00}E{number:00}{ext}");
        }
        var film = $"{title} ({match.Groups[2].Value})";
        return Path.Combine(movies, film, film + ext);
    }

    // Retrouver les fichiers importés avant le passage au modèle Organizer.
    static string ExistingOrPlanned(string planned, string legacy)
    {
        CheckPath(planned);
        if (Path.Exists(planned)) return planned;
        CheckPath(legacy);
        return File.Exists(legacy) ? legacy : planned;
    }

    internal static void CheckPath(string path)
    {
        for (string? p = path; p != null; p = Path.GetDirectoryName(p))
        {
            try
            {
                if (File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Lien interdit dans " + p);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    static string Root(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path))
            throw new IOException("Dossier absolu inaccessible ou absent — " + path);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        CheckPath(full);
        return full;
    }

    public static Entry[] Plan(string input, string movies, string shows, params string[] extra)
    {
        string[] roots = [Root(input), Root(movies), Root(shows), ..extra.Select(Root)];
        foreach (var a in roots)
            if (roots.Count(b => (b + Path.DirectorySeparatorChar).StartsWith(a + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) > 1 || Path.GetPathRoot(a) == a)
                throw new IOException("Choisissez des dossiers distincts, sans imbrication, hors racine du volume.");
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
        var rows = new List<Entry>();
        foreach (var f in new DirectoryInfo(roots[0]).EnumerateFiles("*", options).Where(x => Video.IsMatch(x.Extension)))
        {
            var target = Destination(f.Name, roots[1], roots[2]);
            if (target != null)
            {
                CheckPath(target);
                var folder = Directory.GetParent(target)!;
                if (folder.Name.StartsWith("Saison ", StringComparison.Ordinal) && folder.Parent?.Parent?.FullName == roots[2])
                    target = ExistingOrPlanned(target, Path.Combine(folder.Parent.FullName,
                        "Season " + folder.Name[7..], Path.GetFileName(target)));
            }
            var status = target == null ? "Nom à préciser" :
                f.Length == 0 || f.LastWriteTimeUtc > DateTime.UtcNow.AddMinutes(-5) ? "Vide ou récent" :
                Path.Exists(target) ? "Déjà présent" : "Prêt";
            rows.Add(new(f.FullName, target, status, f.Length, f.LastWriteTimeUtc.Ticks));
        }
        return Conflicts(rows);
    }

    public static Entry[] Conflicts(IEnumerable<Entry> rows) => rows.GroupBy(MediaIndex.Key, StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => g.Select(r => r.Status == "Prêt" && g.Count() > 1 ? r with { Status = "Conflit" } : r))
            .OrderBy(r => r.Source, StringComparer.Ordinal).ToArray();

    public static int?[] Choices(Entry[] rows)
    {
        var choices = new int?[rows.Length];
        foreach (var group in Enumerable.Range(0, rows.Length).GroupBy(i => MediaIndex.Key(rows[i]), StringComparer.OrdinalIgnoreCase))
        {
            if (group.All(i => rows[i].Status == "Conflit"))
                foreach (var i in group) choices[i] = group.First();
            else
                foreach (var i in group.Where(i => rows[i].Status == "Prêt")) choices[i] = i;
        }
        return choices;
    }

    public static Entry[] SelectFiles(Entry[] rows, bool[] selection)
    {
        if (selection.Length != rows.Length || !selection.Contains(true))
            throw new ArgumentException("Sélection vide ou périmée.");
        var choices = Choices(rows);
        var used = new HashSet<int>();
        var result = rows.ToArray();
        for (int i = 0; i < rows.Length; i++)
        {
            if (selection[i] && (choices[i] is not int group || !used.Add(group)))
                throw new ArgumentException("Sélection invalide ou doublon.");
            if (choices[i] != null)
                result[i] = rows[i] with { Status = selection[i] ? "Prêt" : "Ignoré" };
        }
        return result;
    }

    public static Entry[] DiscardDuplicate(Entry[] rows, int index)
    {
        var row = rows[index];
        if (row.Target == null || row.Status is not ("Déjà présent" or "Conflit"))
            throw new IOException("Ce fichier n’est pas un doublon.");
        CheckPath(row.Source);
        CheckPath(row.Target);
        var source = new FileInfo(row.Source);
        if (source.Length != row.Size || source.LastWriteTimeUtc.Ticks != row.Modified)
            throw new IOException("Source modifiée.");
        var remaining = rows.Where((_, i) => i != index).ToArray();
        if (row.Status == "Déjà présent" ? !File.Exists(row.Target) :
            !remaining.Any(r => StringComparer.OrdinalIgnoreCase.Equals(MediaIndex.Key(r), MediaIndex.Key(row)) && File.Exists(r.Source)))
            throw new IOException("Doublon introuvable. Relancez l’analyse.");
        File.Delete(row.Source);
        return Conflicts(remaining.Select(r => r.Status == "Conflit" ? r with { Status = "Prêt" } : r));
    }

    public static string? CleanParents(string input, IEnumerable<Entry> removed)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        var folders = new HashSet<string>();
        foreach (var row in removed)
        {
            for (var dir = Directory.GetParent(row.Source); dir != null && dir.FullName != root; dir = dir.Parent)
            {
                if (!dir.FullName.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) break;
                if (!folders.Add(dir.FullName)) break;
            }
        }
        string? warning = null;
        foreach (var folder in folders.OrderByDescending(f => f.Length))
        {
            try
            {
                CheckPath(folder);
                if (!Directory.EnumerateFileSystemEntries(folder).Any())
                    Directory.Delete(folder, recursive: false);
            }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warning ??= "Nettoyage incomplet — " + ex.Message;
            }
        }
        return warning;
    }

    public static void SetTmdb(Entry[] rows, int index, string id, bool allSeasons, Dictionary<string,string> overrides)
    {
        var selected = rows[index];
        if (!allSeasons)
        {
            overrides[selected.Source] = id;
            return;
        }
        if (string.IsNullOrWhiteSpace(selected.SeriesTitle))
            throw new ArgumentException("Sélectionnez un épisode pour corriger une série.");
        foreach (var row in rows)
            if (string.Equals(row.SeriesTitle, selected.SeriesTitle, StringComparison.OrdinalIgnoreCase))
                overrides[row.Source] = id;
    }

    public static async Task<Entry[]> Identify(Entry[] rows, string movies, string shows, string anime, string cartoons,
        Func<Search,Task<MatchInfo?>> lookup, IReadOnlyDictionary<string,string>? overrides = null,
        Func<bool,string,IEnumerable<string>>? existing = null)
    {
        var index = new MediaIndex(movies,shows,anime,cartoons,existing);
        var cache = new Dictionary<Search,MatchInfo?>();
        var result = new List<Entry>();
        foreach (var row in rows)
        {
            if (row.Target == null || row.Status is "Vide ou récent" or "Déjà présent")
            {
                result.Add(row);
                continue;
            }
            var directory = Directory.GetParent(row.Target)!;
            var series = Episode.IsMatch(Regex.Replace(Path.GetFileNameWithoutExtension(row.Source), @"[._\s]+", " ").Trim());
            var query = series ? new Search(directory.Parent!.Name, null, true)
                : new Search(directory.Name[..^7], int.Parse(directory.Name[^5..^1]), false);
            if (overrides != null && overrides.TryGetValue(row.Source, out var manual))
                query = query with { OverrideId = manual };
            if (!cache.TryGetValue(query, out var item))
                cache[query] = item = await lookup(query);
            var year = item?.Year ?? query.Year;
            var title = Regex.Replace(item?.Title ?? "", @"\s+", " ");
            title = Regex.Replace(title, @"[\\/:*?""<>|\x00-\x1f]", "-").Trim(' ', '.');
            var yearSuffix = $" ({year})";
            if (title.EndsWith(yearSuffix, StringComparison.Ordinal)) title = title[..^yearSuffix.Length];
            if (item == null || year is not (>= 1000 and <= 9999) || !Regex.IsMatch(item.Id, @"\A[1-9][0-9]*\z")
                || title.Length == 0 || title[0] is '@' or '#' or '.')
            {
                result.Add(row with { SeriesTitle = series ? query.Title : null, Target = null, Status = "TMDb à confirmer", Category = series ? "Série" : "Film" });
                continue;
            }
            var label = $"{title} ({year})";
            var folder = $"{label} [tmdbid-{item.Id}]";
            var oldTitle = Regex.Replace(item.Title, @"\s*[:/\\]+\s*", " - ");
            oldTitle = Regex.Replace(Regex.Replace(oldTitle, @"[<>""|?*\p{Cc}]", ""), @"\s+", " ").Trim(' ', '.', '-');
            string category, target, legacy;
            if (series)
            {
                category = !item.Animated ? "Série" : item.Japanese ? "Série animée japonaise" : "Série animée";
                var suffix = Path.GetFileName(row.Target)[query.Title.Length..];
                target = Path.Combine(shows, folder, directory.Name, title + suffix);
                legacy = Path.Combine(shows, oldTitle, "Season " + directory.Name[7..], oldTitle + suffix);
            }
            else
            {
                category = !item.Animated ? "Film" : item.Japanese ? "Animé japonais" : "Film d’animation";
                var root = !item.Animated ? movies : item.Japanese ? anime : cartoons;
                var oldLabel = $"{oldTitle} ({year})";
                var ext = Path.GetExtension(row.Target);
                target = Path.Combine(root, folder, label + ext);
                legacy = Path.Combine(root, oldLabel, oldLabel + ext);
            }
            result.Add(index.Resolve(row with { Target = target,
                SeriesTitle = series ? query.Title : null, Category = category, Tmdb = (series ? "tv/" : "movie/") + item.Id }, legacy));
        }
        return Conflicts(result);
    }

    // Linux NFS may reject RENAME_NOREPLACE. LINK also creates a name exclusively,
    // with no payload transfer. Never retry ambiguous I/O errors as a copy.
    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    private static extern int RenameExclusive(int fromDir, string source, int toDir, string target, uint flags);

    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int LinkExclusive(string source, string target);

    private static string? TryNative(Entry row, CancellationToken token)
    {
        const int cwd = -100, crossDevice = 18, unsupported = 95, invalid = 22, unavailable = 38;
        var target = row.Target!;
        int error;
        try
        {
            if (RenameExclusive(cwd, row.Source, cwd, target, 1) == 0) return "Renommage natif";
            error = Marshal.GetLastPInvokeError();
        }
        catch (EntryPointNotFoundException) { error = unavailable; }
        if (error == crossDevice) return null;
        if (error is not (unsupported or invalid or unavailable)) throw Failure(error);
        token.ThrowIfCancellationRequested();
        if (LinkExclusive(row.Source, target) != 0)
        {
            error = Marshal.GetLastPInvokeError();
            if (error is crossDevice or unsupported or unavailable or 1 or 31) return null;
            throw Failure(error);
        }

        // If interrupted here, keep both names. A subsequent plan blocks the collision.
        CheckPath(target);
        CheckPath(row.Source);
        foreach (var path in new[] { target, row.Source })
        {
            var info = new FileInfo(path);
            if (info.Length != row.Size || info.LastWriteTimeUtc.Ticks != row.Modified)
                throw new IOException("Fichier modifié pendant le déplacement. Vérifiez les deux chemins.");
        }
        token.ThrowIfCancellationRequested();
        File.Delete(row.Source);
        return "Lien physique NAS";

        static IOException Failure(int errno) => new(errno == 17 ? "Destination déjà présente" :
            "Déplacement impossible — " + Marshal.GetPInvokeErrorMessage(errno));
    }

    public static async Task<string> Transfer(Entry row, bool move, CancellationToken token, Action<int,long>? progress = null)
    {
        if (row.Status != "Prêt" || row.Target == null) throw new IOException("Import bloqué");
        CheckPath(row.Source);
        CheckPath(row.Target);
        var folder = Path.GetDirectoryName(row.Target)!;
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, $".{Guid.NewGuid():N}.part");
        void Validate()
        {
            var f = new FileInfo(row.Source);
            if (f.Length != row.Size || f.LastWriteTimeUtc.Ticks != row.Modified)
                throw new IOException("Source modifiée");
        }
        token.ThrowIfCancellationRequested();
        Validate();
        if (move && OperatingSystem.IsLinux())
        {
            progress?.Invoke(3, 0);
            using (File.Open(row.Source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) { }
            token.ThrowIfCancellationRequested();
            var method = TryNative(row, token);
            if (method != null) return method;
        }
        bool created = false;
        try
        {
            var buffer = new byte[1024 * 1024];
            async Task<byte[]> ReadPhase(Stream input, Stream? output, int phase)
            {
                using var digest = output == null ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
                long bytes = 0;
                progress?.Invoke(phase, 0);
                while (await input.ReadAsync(buffer, token) is int n && n > 0)
                {
                    if (output != null) await output.WriteAsync(buffer.AsMemory(0,n), token);
                    else digest!.AppendData(buffer, 0, n);
                    bytes += n;
                    progress?.Invoke(phase, bytes);
                }
                if (bytes != row.Size) throw new IOException("Taille inattendue");
                return digest?.GetHashAndReset() ?? [];
            }
            using (var source = File.Open(row.Source, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    await ReadPhase(source, output, 0);
                    output.Flush(true);
                }
                source.Position = 0;
                using var copy = File.OpenRead(temp);
                var hash = await ReadPhase(source, null, 1);
                var copiedHash = await ReadPhase(copy, null, 2);
                if (!hash.SequenceEqual(copiedHash)) throw new IOException("Copie non conforme");
                Validate();
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, row.Target, false);
            created = false;
            if (move)
            {
                Validate();
                File.Delete(row.Source);
            }
        }
        finally { if (created) File.Delete(temp); }
        return "Copie vérifiée";
    }
}
