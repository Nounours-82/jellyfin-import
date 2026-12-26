using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.NasImport;

public sealed class Settings : BasePluginConfiguration
{
    public string Input { get; set; } = "";
    public string Movies { get; set; } = "";
    public string Shows { get; set; } = "";
    public bool UseTmdb { get; set; }
    public string Anime { get; set; } = "";
    public string Cartoons { get; set; } = "";
    public bool Move { get; set; }
}

public sealed class Plugin : BasePlugin<Settings>, IHasWebPages
{
    internal static Plugin Instance { get; private set; } = null!;
    public Plugin(MediaBrowser.Common.Configuration.IApplicationPaths paths,
        MediaBrowser.Model.Serialization.IXmlSerializer xml) : base(paths, xml) => Instance = this;
    public override string Name => "Import";
    public override Guid Id => new("82645dd1-2cd1-4fc6-8427-82050aa62a95");
    public override string Description => "Importer et classer des films et des épisodes depuis le NAS.";
    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new() { Name = "NasImport", DisplayName = Name, EmbeddedResourcePath = "NasImport.html",
            EnableInMainMenu = true, MenuIcon = "drive_file_move" };
    }
}

[ApiController, Route("NasImport")]
[Authorize(Policy = MediaBrowser.Common.Api.Policies.RequiresElevation)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ImportController(ILibraryManager library, MediaBrowser.Controller.Providers.IProviderManager providers, Microsoft.Extensions.Hosting.IHostApplicationLifetime lifetime) : ControllerBase
{
    static readonly SemaphoreSlim Gate = new(1,1);
    static (Guid Id, bool Move, Entry[] Rows, Dictionary<string,string> Overrides)? preview;

    private sealed record Snapshot(Guid Id, bool Running, bool Move, Entry[] Rows,
        int Index = -1, int Phase = 0, long Bytes = 0, string? Error = null, string? Warning = null);
    private static volatile Snapshot? current;

    private static readonly string PluginVersion = typeof(Plugin).Assembly.GetName().Version!.ToString(3);

    [HttpGet("progress")]
    public IActionResult Progress() => Ok(new { job = current, version = PluginVersion });

    [HttpPost("acknowledge")]
    public IActionResult Acknowledge([FromQuery] Guid id)
    {
        if (!Gate.Wait(0)) return Conflict("Import en cours");
        try
        {
            if (current is not { Running: false } job || job.Id != id)
                return Conflict("Le bilan a changé.");
            current = null;
            return Ok(new { acknowledged = true });
        }
        finally { Gate.Release(); }
    }

    IEnumerable<string> Existing(bool series, string id) =>
        library.GetItemList(new MediaBrowser.Controller.Entities.InternalItemsQuery
        {
            IncludeItemTypes = [series ? Jellyfin.Data.Enums.BaseItemKind.Series : Jellyfin.Data.Enums.BaseItemKind.Movie],
            HasAnyProviderId = new() { ["Tmdb"] = id },
            IsVirtualItem = false,
            Recursive = true
        }).Where(item => item.ProviderIds.GetValueOrDefault("Tmdb") == id).Select(item => item.Path);

    [HttpPost("run")]
    public async Task<IActionResult> Run([FromQuery] Guid? id, CancellationToken token,
        [FromQuery] Guid? revise, [FromQuery] int? index, [FromQuery] int? tmdb, [FromQuery] bool allSeasons = false, [FromQuery] int? discard = null,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] bool[]? selection = null)
    {
        if (!await Gate.WaitAsync(0, token)) return Conflict("Import déjà en cours");
        bool handedOff = false;
        try
        {
            var c = Plugin.Instance.Configuration;
            var rows = Importer.Plan(c.Input, c.Movies, c.Shows, c.UseTmdb ? [c.Anime,c.Cartoons] : []);
            var overrides = new Dictionary<string,string>();
            Entry? selected = null;
            if (id != null || revise != null)
            {
                if (preview is not {} prior || prior.Id != (revise ?? id) || prior.Move != c.Move
                    || !rows.Select(r => (r.Source,r.Size,r.Modified)).SequenceEqual(prior.Rows.Select(r => (r.Source,r.Size,r.Modified))))
                    return Conflict("Aperçu périmé, relancez l’analyse.");
                overrides = new(prior.Overrides);
                if (revise != null)
                {
                    if (id != null || !c.UseTmdb || index is not >= 0 || index >= rows.Length || tmdb is not > 0)
                        return BadRequest("Correction TMDb invalide.");
                    selected = prior.Rows[index.Value];
                    if (selected.Category == null) return BadRequest("Fichier non identifiable.");
                    Importer.SetTmdb(prior.Rows, index.Value, tmdb.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), allSeasons, overrides);
                }
            }
            if (c.UseTmdb)
                rows = await Importer.Identify(rows, c.Movies, c.Shows, c.Anime, c.Cartoons, new Catalog(providers,token).Find, overrides, Existing);
            if (selected != null && rows[index!.Value].Tmdb == null)
                return BadRequest("Fiche TMDb introuvable ou incomplète. Vérifiez le numéro et le type de fiche.");
            string? warning = null;
            if (discard is int i)
            {
                if (id == null || revise != null || i < 0 || i >= rows.Length)
                    return BadRequest("Sélection invalide.");
                if (preview is not {} original || !rows.SequenceEqual(original.Rows))
                    return Conflict("Aperçu périmé, relancez l’analyse.");
                var removed = rows[i];
                rows = Importer.DiscardDuplicate(rows, i);
                overrides.Remove(removed.Source);
                warning = Importer.CleanParents(c.Input, [removed]);
            }
            if (id == null || discard != null)
            {
                var key = Guid.NewGuid();
                preview = (key, c.Move, rows, overrides);
                return Ok(new { key, rows, choices = Importer.Choices(rows), move = c.Move, warning });
            }
            if (preview is not {} p || p.Id != id || p.Move != c.Move || !rows.SequenceEqual(p.Rows))
                return Conflict("Aperçu périmé, relancez l’analyse.");
            rows = Importer.SelectFiles(rows, selection ?? []);
            preview = null;
            var job = new Snapshot(p.Id, true, p.Move, rows);
            current = job;
            var manager = library;
            var stopping = lifetime.ApplicationStopping;
            var input = c.Input;
            _ = Task.Run(() => Process(job, manager, stopping, input));
            handedOff = true;
            return Ok(new { job });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return BadRequest(ex.Message);
        }
        finally { if (!handedOff) Gate.Release(); }
    }

    private static async Task Process(Snapshot job, ILibraryManager manager, CancellationToken token, string input)
    {
        var rows = job.Rows.ToArray();
        string? error = null;
        try
        {
            for (int i = 0; i < rows.Length; i++)
            {
                if (rows[i].Status != "Prêt") continue;
                token.ThrowIfCancellationRequested();
                var active = job with { Index = i, Rows = rows.ToArray() };
                current = active;
                try
                {
                    var method = await Importer.Transfer(rows[i], job.Move, token, (phase, bytes) =>
                        current = active with { Phase = phase, Bytes = bytes });
                    rows[i] = rows[i] with { Method = method, Status = job.Move ? "Déplacé" : "Copié" };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    rows[i] = rows[i] with { Status = "Erreur — " + ex.Message };
                }
            }
            manager.QueueLibraryScan();
        }
        catch (Exception ex) { error = ex.Message; }
        finally
        {
            current = job with { Running = false, Rows = rows, Error = error,
                Warning = Importer.CleanParents(input, rows.Where(r => r.Status == "Déplacé")) };
            Gate.Release();
        }
    }
}
