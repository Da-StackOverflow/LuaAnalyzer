from pathlib import Path
import json
from zipfile import ZipFile, ZIP_DEFLATED
from xml.sax.saxutils import escape

root = Path(__file__).resolve().parent
p = json.loads((root / 'package.json').read_text(encoding='utf8'))
manifest = f'''<PackageManifest Version="2.0.0" xmlns="http://schemas.microsoft.com/developer/vsx-schema/2011"><Metadata><Identity Language="en-US" Id="{p['name']}" Version="{p['version']}" Publisher="{p['publisher']}"/><DisplayName>{escape(p['displayName'])}</DisplayName><Description>{escape(p['description'])}</Description><Properties><Property Id="Microsoft.VisualStudio.Code.Engine" Value="{p['engines']['vscode']}"/></Properties></Metadata><Installation><InstallationTarget Id="Microsoft.VisualStudio.Code"/></Installation><Dependencies/><Assets><Asset Type="Microsoft.VisualStudio.Code.Manifest" Path="extension/package.json" Addressable="true"/></Assets></PackageManifest>'''
types = '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="json" ContentType="application/json"/><Default Extension="js" ContentType="application/javascript"/><Default Extension="vsixmanifest" ContentType="text/xml"/></Types>'
path = root / f"{p['name']}-{p['version']}.vsix"
with ZipFile(path, 'w', ZIP_DEFLATED) as package:
    package.writestr('[Content_Types].xml', types)
    package.writestr('extension.vsixmanifest', manifest)
    for file in ['package.json', p['main'].removeprefix('./')]:
        package.write(root / file, 'extension/' + file)
import hashlib, sys
if '--release' in sys.argv:
    release = {'id': p['publisher'] + '.' + p['name'], 'version': p['version'], 'sha256': hashlib.sha256(path.read_bytes()).hexdigest()}
    pending = root / 'release.json.tmp'
    pending.write_text(json.dumps(release, indent=2), encoding='utf8')
    pending.replace(root / 'release.json')
print(path)
