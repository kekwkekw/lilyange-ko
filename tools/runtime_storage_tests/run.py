"""Build a temporary .NET host. All network, filesystem fault and time inputs are local."""
import argparse, os, subprocess, tempfile
from pathlib import Path
tool=Path(__file__).resolve().parent
root=tool.parents[1]
parser=argparse.ArgumentParser()
parser.add_argument('output',type=Path)
parser.add_argument('--baseline',type=Path,help='Folder with unpatched c8 sources')
parser.add_argument('--images',type=Path,help='Optional complete CDN root to validate image catalog')
parser.add_argument('--dotnet',default='dotnet')
a=parser.parse_args()
a.output=a.output.resolve()
a.output.parent.mkdir(exist_ok=True,parents=True)
src=root/'source/LilyMod/src'
old=a.baseline.resolve() if a.baseline else None
def read(name):
    path=(old or src)/name
    return path.read_text(encoding='utf-8-sig')
def splice(s,left,right):return s[s.index(left):s.index(right,s.index(left))]
def replace(s,before,after):
    assert s.count(before)==1,before
    return s.replace(before,after)
with tempfile.TemporaryDirectory(prefix="lily-storage-") as folder:
    w=Path(folder)
    def write(name,text): (w/name).write_text(text,encoding='utf8')
    write('NuGet.Config','<configuration><packageSources><clear /></packageSources></configuration>')
    write('Host.csproj',"""<Project Sdk="Microsoft.NET.Sdk">
      <PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>
       <OutputType>Exe</OutputType><NuGetAudit>false</NuGetAudit><UseSharedCompilation>false</UseSharedCompilation>
      </PropertyGroup><ItemGroup><EmbeddedResource Include="seed.zip" LogicalName="LilyMod.starter.zip" />
        <EmbeddedResource Include="capture_policy.json" LogicalName="LilyMod.capture_policy.json" /></ItemGroup>
    </Project>""")
    write('Program.cs',(tool/'Program.cs').read_text('utf8'))
    for name in ('PresentationRules.cs','DialogueSettings.cs','CaptureContract.cs','capture_policy.json'):
        write(name,read(name))
    auth=replace(read('AuthCapture.cs'),'Il2CppSystem.Collections.Generic.Dictionary','System.Collections.Generic.Dictionary')
    write('AuthCapture.cs',replace(auth,'private static void ProcessAndWrite','internal static void ProcessAndWrite'))
    write('DisplayCatalog.cs',read('DisplayCatalog.cs'))
    seed=replace(read('build_seed.py'),"Path(__file__).resolve().parents[3]",'Path('+repr(str(root))+')')
    write('seed.py',seed)
    subprocess.run([os.sys.executable,'-B','seed.py','seed.zip'],check=True,cwd=w)
    cache=replace(read('LilytransCache.cs'),'new HttpClient { Timeout','new HttpClient(new FakeHttp()) { Timeout')
    cache=replace(cache,'await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken)','await FakeHttp.Delay(TimeSpan.FromSeconds(30), cancellationToken)')
    cache=cache.replace('until>Environment.TickCount64','until>FakeHttp.Now')
    cache=replace(cache,'File.WriteAllBytes(tmp, bytes);','FakeHttp.BeforeWrite?.Invoke(path);File.WriteAllBytes(tmp, bytes);')
    cache=replace(cache,'File.Move(tmp, path, overwrite: true);','FakeHttp.BeforeMove?.Invoke(path);File.Move(tmp, path, overwrite: true);')
    write('LilytransCache.cs',cache)
    g=read('GenerationStore.cs')
    g=replace(g,'probe=CheckLimit(cdn,reserve:true);',
              'if(attempt>1)FakeHttp.AfterSlot?.Invoke();probe=CheckLimit(cdn,reserve:true);')
    # PC host uses synthetic revision tokens to exercise Android reuse separately
    # from the portable full-verification path.
    g=replace(g,'if(!statAvailable)return default;', '''if(FakeHttp.RevisionId>0 && File.Exists(path))
            return new(1,2,new FileInfo(path).Length,3,4,5,FakeHttp.RevisionId);
        if(!statAvailable)return default;''')
    g=g.replace('LimitedUntil(cdn)<=Environment.TickCount64','LimitedUntil(cdn)<=FakeHttp.Now')
    g=replace(g,'stamp=ImageStamp(path);','Interlocked.Increment(ref FakeHttp.PngChecks);stamp=ImageStamp(path);')
    g=replace(g,"BodyIdle=TimeSpan.FromSeconds(30)","BodyIdle=TimeSpan.FromMilliseconds(200)")
    g=replace(g,"FileBackoff=TimeSpan.FromMilliseconds(1500)","FileBackoff=TimeSpan.FromMilliseconds(75)")
    g=replace(g,"limit.CancelAfter(TimeSpan.FromMinutes(8))","limit.CancelAfter(FakeHttp.Limit)")
    branch=next(line for line in g.splitlines() if 'if(Verified' in line and '(target,e.Sha256' in line and ')return;' in line)
    g=replace(g,branch,branch.replace(')return;','){FakeHttp.VerifiedAsset?.Invoke(target);return;}'))
    tick=splice(g,'internal static void TickSync()', 'private static async Task<byte[]> Download')
    write('GenerationStore.cs',g.replace(tick,tick.replace('Environment.TickCount64','FakeHttp.Now')))
    display=read('Display.cs')
    storage=splice(display,'public static partial class LilytransStore','internal static partial class Display')
    validation=splice(display,'static bool On(JsonElement','internal static void Set(')
    write('TextureDecode.cs',read('TextureDecode.cs').replace('Environment.TickCount64','FakeHttp.Now'))
    gacha=read('GachaDisplay.cs')
    draw=splice(gacha,'static GachaCanvasManager manager;', 'internal static void Observe(')
    draw+=splice(gacha,'static void ClearArt()', 'static string Fingerprint(')
    draw+=splice(gacha,'static bool Match(', 'static RectTransform Child(')
    draw+=gacha[gacha.index('static void Draw(){'):gacha.rindex('}')]
    write('GachaDraw.cs',replace((tool/'GachaDraw.cs').read_text('utf8'),'// REAL_DRAW',
                                 draw.replace('Environment.TickCount64','FakeHttp.Now')))
    validation+='internal static long PlateDelay(string k)=>plateDecoder.Deadline(k,k)-FakeHttp.Now;'
    validation+=splice(read('GachaDisplay.cs'),'static byte[] ReadPlate','static bool Label(').replace(
        'static byte[] ReadPlate','internal static byte[] ReadPlate').replace(
        'static Texture2D PlateTexture','internal static Texture2D PlateTexture')
    queue=next(line for line in display.splitlines() if 'ConcurrentQueue<' in line and 'Queue=new();' in line)
    tick=splice(display,'while(Queue.TryDequeue','}catch')
    write('Display.cs','using UnityEngine;using System.Text.Json;using System.Collections.Concurrent;namespace LilyMod;\n'+storage+
          'internal static partial class Display {\n'+queue+'\ninternal static void Tick(){'+tick+'}\n'+validation+'}\n')
    img=read('ImagePatch.cs')
    image=splice(img,'public sealed class ImageEntry','[ThreadStatic]')
    image+=splice(img,'public static List<ImageEntry> ParseCatalog','public static void RefreshActiveImages')
    image+=splice(img,'internal static byte[] VerifiedPayload','private static string UrlKey(')
    image=image.replace('private static bool shapeHook;', 'static readonly List<int> Waiting=new();')
    image+='internal static bool Korean=>true;'
    if 'bool catalogChanged' in image:
        image+='internal static void RefreshMock(){_=catalogChanged;catalogChanged=false;FakeHttp.Refresh();}'
    image+='static void UndoPhrases(){} static readonly Dictionary<string,(int w,int h)> Sizes=new();static string UrlKey(string url)=>"url:"+url;internal static string Loaded => LoadedCatalogSha;internal static void Reset(){LoadedCatalogSha=null;Textures.Clear();Decoder.Reset();_=checkOwners;} }'
    write('ImagePatch.cs','using System.Text;using System.Text.Json;using Sprite=System.Object;using UnityEngine; namespace LilyMod;\n'+image)
    main=splice(read('LilyModCoreAndNani.cs'),'if (LilytransStore.PendingImageReload)','if (++_pruneCounter')
    main=main.replace("ImagePatch.RefreshCatalogImages","ImagePatch.RefreshActiveImages")
    main=main.replace("ImagePatch.RefreshActiveImages","ImagePatch.RefreshMock" if 'bool catalogChanged' in image else "FakeHttp.Refresh")
    write('Main.cs','namespace LilyMod; public static partial class LilytransStore { static void MainStep(){'+main+'} }')
    subprocess.run([a.dotnet,'build','-c','Release','--nologo','-v:q'],cwd=w,check=True)
    command=[a.dotnet,'bin/Release/net10.0/Host.dll',str(a.output),str(root)]
    if a.images:command.append(str(a.images.resolve()))
    proc=subprocess.run(command,cwd=w)
    raise SystemExit(proc.returncode)
