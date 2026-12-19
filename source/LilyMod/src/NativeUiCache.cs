using System.Security.Cryptography;

namespace LilyMod;

internal static class NativeUiCache
{
    internal static string Install(string directory,byte[] data)
    {
        var hash=Convert.ToHexString(SHA256.HashData(data));
        string dex=Path.Combine(directory,"lily-native-ui-"+hash[..16]+".dex");
        // A previous interrupted write can leave a truncated file under the right name.
        if(!LilytransStore.Verified(dex,hash))LilytransStore.AtomicWriteBytes(dex,data);
        if(!LilytransStore.Verified(dex,hash))throw new InvalidDataException("Incomplete native UI cache");
        return dex;
    }
}
