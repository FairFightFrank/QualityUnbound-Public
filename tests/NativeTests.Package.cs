using System;
using System.IO;
using System.Security.Cryptography;
using QualityUnbound;

public static partial class NativeTests
{
    static void PackageIdentity()
    {
        var temp=Directory.CreateTempSubdirectory("qu-package-");
        try
        {
            var root=temp.FullName;
            var external=Path.Combine("Data","Mods","QualityUnbound");
            var config=Path.Combine(root,"Config.json");
            var sources=Path.Combine(root,"CSharp");
            Check(QualityPlugin.SettingsDirectory(root)==external,"Workshop settings stay outside the mod");
            File.WriteAllText(config,"{}");
            Check(QualityPlugin.SettingsDirectory(root)==external,"A JSON file alone does not select development settings");
            Directory.CreateDirectory(sources);
            Check(QualityPlugin.SettingsDirectory(root)==root,"Development settings follow the LuaCs package directory");
            File.Delete(config);
            Check(QualityPlugin.SettingsDirectory(root)==external,"Sources alone do not select development settings");

            string Pack(string side,byte value)
            {
                var folder=Directory.CreateDirectory(Path.Combine(root,"bin",side));
                var data=new byte[]{value};
                File.WriteAllBytes(Path.Combine(folder.FullName,"QualityUnbound.dll"),data);
                return Convert.ToHexString(SHA256.HashData(data));
            }
            var client=Pack("Client",1);
            bool missing=false;
            try { SyncService.PackageHash(root); }
            catch(IOException) { missing=true; }
            Check(missing,"A missing server DLL prevents package verification");
            var server=Pack("Server",2);
            var pair=SyncService.PackageHash(root);
            Check(pair==SyncService.Hash(SyncService.Build+"|"+client+"|"+server),"Both targets use the client then server package identity");
            File.WriteAllText(Path.Combine(sources,"fixture.cs"),"// local source");
            File.WriteAllText(config,"{}");
            Check(SyncService.PackageHash(root)==pair,"Local sources and settings do not change package identity");
            Pack("Client",3);
            Check(SyncService.PackageHash(root)!=pair,"Client binary contributes to package identity");
            Pack("Client",1);
            Pack("Server",4);
            Check(SyncService.PackageHash(root)!=pair,"Server binary contributes to package identity");
        }
        finally { temp.Delete(true); }
    }
}
