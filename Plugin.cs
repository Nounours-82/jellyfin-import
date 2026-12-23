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
    static (Guid Id, bool Move, Entry[] Rows)? preview;

    private sealed record Snapshot(Guid Id, bool Running, bool Move, Entry[] Rows,
        int Index = -1, int Phase = 0, long Bytes = 0, string? Error = null);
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

    [HttpPost("run")]
    public async Task<IActionResult> Run([FromQuery] Guid? id, CancellationToken token)
    {
        if (!await Gate.WaitAsync(0, token)) return Conflict("Import déjà en cours");
        bool handedOff = false;
        try
        {
            var c = Plugin.Instance.Configuration;
            var rows = Importer.Plan(c.Input, c.Movies, c.Shows, c.UseTmdb ? [c.Anime,c.Cartoons] : []);
            if (c.UseTmdb)
                rows = await Importer.Identify(rows, c.Movies, c.Shows, c.Anime, c.Cartoons, new Catalog(providers,token).Find);
            if (id == null)
            {
                var key = Guid.NewGuid();
                preview = (key, c.Move, rows);
                return Ok(new { key, rows, move = c.Move });
            }
            if (preview is not {} p || p.Id != id || p.Move != c.Move || !rows.SequenceEqual(p.Rows))
                return Conflict("Aperçu périmé, relancez l’analyse.");
            preview = null;
            var job = new Snapshot(p.Id, true, p.Move, rows);
            current = job;
            var manager = library;
            var stopping = lifetime.ApplicationStopping;
            _ = Task.Run(() => Process(job, manager, stopping));
            handedOff = true;
            return Ok(new { job });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return BadRequest(ex.Message);
        }
        finally { if (!handedOff) Gate.Release(); }
    }

    private static async Task Process(Snapshot job, ILibraryManager manager, CancellationToken token)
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
            current = job with { Running = false, Rows = rows, Error = error };
            Gate.Release();
        }
    }
}
