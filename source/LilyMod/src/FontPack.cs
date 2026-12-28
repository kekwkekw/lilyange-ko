using System.Security.Cryptography;

namespace LilyMod;

// Keep the shipping archive compatible with KoPatcher. Never overwrite loose user fonts.
internal static class FontPack
{
    internal const string BundleHash = "AB46A90D4E01CC594A892658B8E49432C364FAD89F0266822375D11543C14FE0";
    internal static string Resolve(string root)
    {
        var dir=Path.Combine(root,"cache","fontpacks",BundleHash);
        Directory.CreateDirectory(dir);
        foreach (string name in new[]{"NOTICE.txt","ResourceHanRounded-OFL.txt","lilyfonts.bundle"}) {
            var path=Path.Combine(dir,name);
            using var source=typeof(FontPack).Assembly.GetManifestResourceStream("LilyMod.fonts."+name)
                ?? throw new FileNotFoundException(name);
            string hash=name=="lilyfonts.bundle" ? BundleHash : Convert.ToHexString(SHA256.HashData(source));
            if(File.Exists(path) && Matches(path,hash))continue;
            source.Position=0;
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    source.CopyTo(output);
                if(!Matches(temp,hash))throw new InvalidDataException(name);
                File.Move(temp,path,true);
            } finally { if(File.Exists(temp))File.Delete(temp); }
        }
        return Path.Combine(dir,"lilyfonts.bundle");
    }
    static bool Matches(string path,string expected)
    {
        using var file=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file))==expected;
    }

    static int cleanupQueued;
    internal static void AfterLoad(string root) {
        if(Interlocked.Exchange(ref cleanupQueued,1)!=0)return;
        _=Task.Run(()=>{
            try { Trim(root); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        });
    }

    // Run only after Unity opened the bundle and the Korean glyph checks passed.
    // The newest previously used pack stays available for rollback.
    internal static void Trim(string root) {
        static bool Link(string path)=>(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;
        var cache=Path.Combine(root,"cache");
        var packs=Path.Combine(cache,"fontpacks");
        var active=Path.Combine(packs,BundleHash);
        if(Link(cache)||Link(packs)||Link(active)||!File.Exists(Path.Combine(active,"lilyfonts.bundle")))return;
        var dirs=Directory.EnumerateDirectories(packs)
            .Where(d=>Path.GetFileName(d) is {Length:64} name && name.All(Uri.IsHexDigit)
                      && !name.Equals(BundleHash,StringComparison.OrdinalIgnoreCase) && !Link(d))
            .OrderByDescending(Directory.GetLastWriteTimeUtc).ToList();
        if(dirs.Count==0)return;
        Directory.SetLastWriteTimeUtc(active,DateTime.UtcNow);
        if(dirs.Count==1)return;
        var cutoff=DateTime.UtcNow.AddDays(-1);
        bool reserved=false;
        foreach(var dir in dirs) {
            var files=Directory.GetFileSystemEntries(dir);
            if(files.Any(p=>Link(p)||Directory.Exists(p)||
               Path.GetFileName(p) is not ("lilyfonts.bundle" or "NOTICE.txt" or "ResourceHanRounded-OFL.txt")))continue;
            var bundle=Path.Combine(dir,"lilyfonts.bundle");
            if(!File.Exists(bundle)||new FileInfo(bundle).Length is <=0 or >33554432 ||
               !Matches(bundle,Path.GetFileName(dir).ToUpperInvariant()))continue;
            if(!reserved){reserved=true;continue;}
            if(Directory.GetLastWriteTimeUtc(dir)>=cutoff || files.Any(p=>File.GetLastWriteTimeUtc(p)>=cutoff))continue;
            foreach(var p in files)File.Delete(p);
            Directory.Delete(dir,false);
        }
    }
}
