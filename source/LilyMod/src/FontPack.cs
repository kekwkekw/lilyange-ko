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
}
