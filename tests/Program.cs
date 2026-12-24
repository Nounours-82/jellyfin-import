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
    Assert(b.Target==Path.Combine(shows,"Dark","Season 01","Dark - S01E02.mp4"));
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
            "Dark" => new("Série : Test","3",true,true),
            "Drama" => new("Le film","4",false,true),
            _ => null
        });
    });
    Assert(calls==5);
    Assert(identified.Single(r=>r.Tmdb=="movie/1").Target==Path.Combine(anime,"Mon voisin Totoro (1988)","Mon voisin Totoro (1988).mkv"));
    Assert(identified.Single(r=>r.Tmdb=="movie/2").Target!.StartsWith(cartoons));
    Assert(identified.Single(r=>r.Tmdb=="movie/4").Target!.StartsWith(movies));
    Assert(identified.Count(r=>r.Target==null && r.Status!="Prêt")==1);
    Assert(identified.Any(r=>r.Target==Path.Combine(shows,"Série - Test","Season 01","Série - Test - S01E02.mkv")));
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
        q => Task.FromResult<MatchInfo?>(q.OverrideId == "20" ? new("Titre","20",false,false) : null),manual);
    Assert(seriesRows.Count(r => r.Tmdb == "tv/20") == 3);
    Assert(seriesRows.Any(r => r.Target == Path.Combine(shows,"Titre","Season 02","Titre - S02E01.mkv")));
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
    Console.WriteLine("OK");
}
finally {root.Delete(true);}
