using Jellyfin.Plugin.NasImport;
var root = Directory.CreateTempSubdirectory();
try
{
    var input = root.CreateSubdirectory("in").FullName;
    var movies = root.CreateSubdirectory("films").FullName;
    var shows = root.CreateSubdirectory("series").FullName;
    Entry[] Plan() => Importer.Plan(input,movies,shows);
    void Assert(bool ok) { if (!ok) throw new Exception("Échec du test"); }
    string Add(string name)
    {
        var path = Path.Combine(input,name);
        File.WriteAllText(path,"video");
        File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddHours(-1));
        return path;
    }
    var film = Add("Dune.2021.1080p.mkv");
    var ep = Add("Dark.S1E2.mp4");
    Add("Inconnu.mkv");
    Add("Dark.S01E02E03.mkv");
    Add("notes.txt");
    var rows = Plan();
    Assert(rows.Length == 4 && rows.Count(r=>r.Status=="Prêt")==2);
    var a = rows.Single(r=>r.Source==film);
    var b = rows.Single(r=>r.Source==ep);
    Assert(a.Target==Path.Combine(movies,"Dune (2021)","Dune (2021).mkv"));
    Assert(b.Target==Path.Combine(shows,"Dark","Saison 01","Dark - S01E02.mp4"));
    await Importer.Transfer(a,false,default);
    try { await Importer.Transfer(b,true,new CancellationToken(true)); Assert(false); } catch(OperationCanceledException){}
    Assert(File.Exists(ep) && !File.Exists(b.Target));
    var method = await Importer.Transfer(b,true,default);
    Console.WriteLine(method);
    if (OperatingSystem.IsLinux()) Assert(method is "Renommage natif" or "Lien physique NAS");
    Assert(File.Exists(film) && !File.Exists(ep) && File.ReadAllText(b.Target!)=="video");
    Assert(Plan().Single(r=>r.Source==film).Status=="Déjà présent");
    File.WriteAllText(a.Target!,"existing");
    try { await Importer.Transfer(a,true,default); Assert(false); } catch(IOException){}
    Assert(File.Exists(film) && File.ReadAllText(a.Target!)=="existing");
    var other = Add("Dune.2024.mkv");
    var c = Plan().Single(r=>r.Source==other);
    File.AppendAllText(other,"changed");
    try { await Importer.Transfer(c,true,default); Assert(false); } catch(IOException){}
    Assert(File.Exists(other) && !File.Exists(c.Target));
    Add("Test.2000.mkv");
    Add("Test (2000).mkv");
    Assert(Plan().Count(r=>r.Status=="Conflit")==2);
    try { Importer.Plan(input,input,shows); Assert(false); } catch(IOException){}
    Assert(!root.EnumerateFiles("*.part",SearchOption.AllDirectories).Any());
    var anime = root.CreateSubdirectory("anime").FullName;
    var cartoons = root.CreateSubdirectory("cartoons").FullName;
    var batch = new List<Entry>();
    foreach (var name in new[]{"Totoro.1988.mkv","Bambi.1942.mp4","Mystere.2010.mkv","Dark.S01E02.mkv","Dark.S01E03.mkv","Drama.2015.mkv"})
        batch.Add(new Entry(name,Importer.Destination(name,movies,shows),"Prêt",10,0));
    int calls = 0;
    var identified = await Importer.Identify(batch.ToArray(),movies,shows,anime,cartoons,q=>{
        calls++;
        return Task.FromResult<MatchInfo?>(q.Title switch {
            "Totoro" => new("Mon voisin Totoro","1",true,true),
            "Bambi" => new("Bambi","2",true,false),
            "Dark" => new("Série : Test","3",true,true,2017),
            "Drama" => new("Le film","4",false,true),
            _ => null
        });
    });
    Assert(calls==5);
    Assert(identified.Single(r=>r.Tmdb=="movie/1").Target==Path.Combine(anime,"Mon voisin Totoro (1988) [tmdbid-1]","Mon voisin Totoro (1988).mkv"));
    Assert(identified.Single(r=>r.Tmdb=="movie/2").Target!.StartsWith(cartoons));
    Assert(identified.Single(r=>r.Tmdb=="movie/4").Target!.StartsWith(movies));
    Assert(identified.Count(r=>r.Target==null && r.Status!="Prêt")==1);
    Assert(identified.Any(r=>r.Target==Path.Combine(shows,"Série - Test (2017) [tmdbid-3]","Saison 01","Série - Test - S01E02.mkv")));
    var source = identified.Single(r => r.Target == null).Source;
    var corrected = await Importer.Identify(batch.ToArray(),movies,shows,anime,cartoons,
        q => Task.FromResult<MatchInfo?>(q.OverrideId == "42" ? new("Correction","42",false,false,2001) : null),
        new Dictionary<string,string> { [source] = "42" });
    Assert(corrected.Single(r => r.Tmdb == "movie/42").Target!.Contains("Correction (2001)"));
    foreach (var name in new[]{"Dark.S02E01.mkv","Dark.Matter.S01E01.mkv"})
        batch.Add(new Entry(name,Importer.Destination(name,movies,shows),"Prêt",10,0));
    var unknown = await Importer.Identify(batch.ToArray(),movies,shows,anime,cartoons,
        _ => Task.FromResult<MatchInfo?>(null));
    var manual = new Dictionary<string,string>();
    var episode = Array.FindIndex(unknown, r => r.Source == "Dark.S01E02.mkv");
    Importer.SetTmdb(unknown,episode,"10",false,manual);
    Assert(manual.Count == 1 && manual["Dark.S01E02.mkv"] == "10");
    Importer.SetTmdb(unknown,episode,"20",true,manual);
    Assert(manual.Count == 3 && !manual.ContainsKey("Dark.Matter.S01E01.mkv"));
    var seriesRows = await Importer.Identify(batch.ToArray(),movies,shows,anime,cartoons,
        q => Task.FromResult<MatchInfo?>(q.OverrideId == "20" ? new("Titre (2004)","20",false,false,2004) : null),manual);
    Assert(seriesRows.Count(r => r.Tmdb == "tv/20") == 3);
    Assert(seriesRows.Any(r => r.Target == Path.Combine(shows,"Titre (2004) [tmdbid-20]","Saison 02","Titre - S02E01.mkv")));
    Importer.SetTmdb(seriesRows,episode,"30",false,manual);
    Assert(manual.Values.Count(v => v == "20") == 2);
    var nested = Directory.CreateDirectory(Path.Combine(input,"lot","sous"));
    var first = Add(Path.Combine("lot","sous","Test.2020.mkv"));
    var second = Add("Test.2020.mkv");
    var duplicates = Plan().Where(r => r.Source == first || r.Source == second).ToArray();
    var indexToDelete = Array.FindIndex(duplicates,r => r.Source == first);
    Assert(duplicates.All(r => r.Status == "Conflit"));
    var kept = Importer.DiscardDuplicate(duplicates,indexToDelete).Single();
    Assert(kept.Status == "Prêt" && File.Exists(second) && !File.Exists(first));
    Assert(Importer.CleanParents(input,[duplicates[indexToDelete]]) == null);
    Directory.CreateDirectory(Path.Combine(input,"bonus"));
    Add(Path.Combine("bonus","notes.txt"));
    var sidecar = Add(Path.Combine("bonus","extra.mkv"));
    var extra = Plan().Single(r => r.Source == sidecar);
    File.Delete(sidecar);
    Assert(Importer.CleanParents(input,[extra]) == null && File.Exists(Path.Combine(input,"bonus","notes.txt")));
    Assert(!Directory.Exists(nested.Parent!.FullName) && Directory.Exists(input));
    try { Importer.DiscardDuplicate([kept],0); Assert(false); } catch(IOException) {}
    await Importer.Transfer(kept,false,default);
    var existing = Plan().Single(r => r.Source == second);
    File.AppendAllText(second,"changed");
    try { Importer.DiscardDuplicate([existing],0); Assert(false); } catch(IOException) {}
    Assert(File.Exists(second));
    File.SetLastWriteTimeUtc(second,DateTime.UtcNow.AddHours(-1));
    Importer.DiscardDuplicate([Plan().Single(r => r.Source == second)],0);
    Assert(!File.Exists(second) && File.Exists(existing.Target));
    var special = Add("Dark.S00E01.mkv");
    var specialRow = Plan().Single(r => r.Source == special);
    Task<Entry[]> Special(int? year) => Importer.Identify([specialRow],movies,shows,anime,cartoons,
        _ => Task.FromResult<MatchInfo?>(new("Dark","70523",false,false,year)));
    Assert((await Special(null)).Single().Status == "TMDb à confirmer");
    var planned = (await Special(2017)).Single();
    Assert(planned.Target == Path.Combine(shows,"Dark (2017) [tmdbid-70523]","Saison 00","Dark - S00E01.mkv"));
    await Importer.Transfer(planned,false,default);
    Assert((await Special(2017)).Single().Status == "Déjà présent");
    var legacy = Directory.CreateDirectory(Path.Combine(shows,"Dark","Season 03"));
    File.WriteAllText(Path.Combine(legacy.FullName,"Dark - S03E01.mkv"),"ancien");
    var old = Add("Dark.S03E01.mkv");
    Assert(Plan().Single(r => r.Source == old).Status == "Déjà présent");
    var renamed = Directory.CreateDirectory(Path.Combine(shows,"Ancien nom [tmdbid-900]")).FullName;
    var ep1 = Add("New.S01E01.mkv");
    var ep2 = Add("New.S01E02.mp4");
    var ep3 = Add("New.S02E01.mkv");
    Task<Entry[]> Episodes(string id, string? indexed = null) =>
        Importer.Identify(Plan().Where(r => r.Source == ep1 || r.Source == ep2 || r.Source == ep3).ToArray(),
            movies,shows,anime,cartoons,q => Task.FromResult<MatchInfo?>(new("Nouveau",id,false,false,2022)),
            existing: (tv,refId) => tv && refId == id && indexed != null ? [indexed] : []);
    foreach (var name in new[]{"S01","Season 01","Saison 1"})
    {
        var seasonDir = Directory.CreateDirectory(Path.Combine(renamed,name)).FullName;
        var prior = Path.Combine(seasonDir,"Autre.S1E1.1080p.avi");
        File.WriteAllText(prior,"ancienne version");
        var plan = await Episodes("900");
        Assert(plan.Single(r => r.Source == ep1) is { Status: "Déjà présent" } found && found.Target == prior);
        Assert(plan.Single(r => r.Source == ep2).Target == Path.Combine(seasonDir,"Nouveau - S01E02.mp4"));
        Assert(plan.Single(r => r.Source == ep3).Target == Path.Combine(renamed,"Saison 02","Nouveau - S02E01.mkv"));
        Directory.Delete(seasonDir,true);
    }
    var byDb = Directory.CreateDirectory(Path.Combine(shows,"Sans identifiant")).FullName;
    Assert((await Episodes("901",byDb)).All(r => r.Target!.StartsWith(byDb)));
    Assert((await Episodes("900",byDb)).All(r => r.Target == null));
    Directory.CreateDirectory(Path.Combine(renamed,"S01"));
    Directory.CreateDirectory(Path.Combine(renamed,"Season 1"));
    Assert((await Episodes("900")).Count(r => r.Status == "Plusieurs dossiers pour cette saison") == 2);
    var firstFilm = Add("Uno.2010.mp4");
    var nextFilm = Add("Deux.2010.mkv");
    Task<Entry[]> Films(string id, string? indexed = null) =>
        Importer.Identify(Plan().Where(r => r.Source == firstFilm || r.Source == nextFilm).ToArray(),
            movies,shows,anime,cartoons,q => Task.FromResult<MatchInfo?>(new("Film",id,false,false,2010)),
            existing: (tv,refId) => !tv && indexed != null ? [indexed] : []);
    var filmDir = Directory.CreateDirectory(Path.Combine(anime,"Ancien titre [tmdbid-900]")).FullName;
    var priorFilm = Path.Combine(filmDir,"Film renommé.avi");
    File.WriteAllText(priorFilm,"existant");
    Assert((await Films("900")).All(r => r.Status == "Déjà présent" && r.Target == priorFilm));
    var flat = Path.Combine(cartoons,"Ancien.mp4");
    File.WriteAllText(flat,"autre");
    Assert((await Films("902",flat)).All(r => r.Status == "Déjà présent" && r.Target == flat));
    var pair = await Films("903");
    Assert(pair.Length == 2 && pair.All(r => r.Status == "Conflit"));
    var picked = Importer.SelectFiles(pair, [false,true]);
    Assert(picked[0].Status == "Ignoré" && picked[1].Status == "Prêt" && File.Exists(pair[0].Source));
    foreach (bool[] invalid in new bool[][] { [true,true], [false,false], [true] })
    {
        try { Importer.SelectFiles(pair, invalid); Assert(false); }
        catch (ArgumentException) { }
    }
    try { Importer.SelectFiles([pair[0] with { Status = "Déjà présent" }], [true]); Assert(false); }
    catch (ArgumentException) { }
    Assert(Importer.DiscardDuplicate(pair,0).Single().Status == "Prêt");
    Assert(File.Exists(pair[1].Source) && File.Exists(flat) && File.Exists(priorFilm));
    Console.WriteLine("OK");
}
finally {root.Delete(true);}
