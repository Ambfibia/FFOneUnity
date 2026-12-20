from pathlib import Path
import json
ROOT=Path(__file__).resolve().parents[1]

def edit(relative, old, new):
    p=ROOT/relative;s=p.read_text(encoding='utf-8-sig')
    if old not in s:
        if new in s:return
        raise ValueError('Missing edit: '+relative+' '+old[:80])
    p.write_text(s.replace(old,new),encoding='utf-8')

for name,refs in [('Runtime',['Unity.Addressables','Unity.ResourceManager']),('Editor',['Unity.Addressables.Editor','Unity.Addressables','Unity.ResourceManager'])]:
    p=ROOT/f'Assets/Scripts/{name}/FFOne.{name}.asmdef'
    d=json.loads(p.read_text());d['references']=list(dict.fromkeys(d['references']+refs));p.write_text(json.dumps(d,indent=2)+'\n')

edit('Assets/Scripts/Runtime/Content/NativeModelAssets.cs','string path = UnityEditor.AssetDatabase.GetAssetPath(original);','string path = ContentPaths.Legacy(UnityEditor.AssetDatabase.GetAssetPath(original));')
edit('Assets/Scripts/Editor/NativeAssetPublisher.cs','sourcePath = AssetPath(sourcePath);','sourcePath = ContentPaths.Legacy(AssetPath(sourcePath));')
edit('Assets/Scripts/Editor/WorldModelTextureAssets.cs',"string path = assetPath.Replace('\\\\','/');","string path = ContentPaths.Legacy(assetPath).Replace('\\\\','/');")
edit('Assets/Scripts/Editor/WorldModelTextureAssets.cs','string full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(assetPath),uri));','string full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ContentPaths.Legacy(assetPath)),uri));')
for name in ['NativeContentImport','WorldTextureImport','SettingsArtworkImporter']:
    relative=f'Assets/Scripts/Editor/{name}.cs'
    edit(relative,'void OnPreprocessTexture()\n        {','void OnPreprocessTexture()\n        {\n            string assetPath = ContentPaths.Legacy(this.assetPath);')

for folder in ['Assets/Scripts','Assets/Tests']:
    for p in (ROOT/folder).rglob('*.cs'):
        s=p.read_text(encoding='utf-8-sig')
        n=s.replace('Assets/Scenes/Main.unity','Assets/FFOne/Scenes/Bootstrap/Main.unity').replace('Assets/Scenes/NativeWorld.unity','Assets/FFOne/Scenes/Development/NativeWorld.unity')
        if n!=s:p.write_text(n,encoding='utf-8')

print('Content loading and texture identity updated')
