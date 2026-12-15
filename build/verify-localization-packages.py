"""Run with a local NuGet feed containing AwAUI and its dependencies, then the version."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
from xml.sax.saxutils import escape


SOURCES = {
    '': 'new DictionaryLocalizationSource().Add("en", "key", "ok")',
    'Json': 'JsonLocalizationSource.FromString("en", """{"key":"ok"}""")',
    'Xml': 'XmlLocalizationSource.FromString("en", """<resources><string name="key">ok</string></resources>""")',
    'Po': r'PoLocalizationSource.FromString("en", "msgid \"key\"\nmsgstr \"ok\"\n")',
}


def verify(feed, version, fmt, source):
    core = 'AwAUI.Localization'
    package = core + '.' + fmt if fmt else core
    with tempfile.TemporaryDirectory() as folder:
        root = Path(folder)
        (root / 'Check.csproj').write_text(f'''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFrameworks>net10.0;net11.0</TargetFrameworks>
    <RestoreSources>{escape(str(feed))}</RestoreSources>
    <RestorePackagesPath>$(MSBuildProjectDirectory)/cache</RestorePackagesPath>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup><PackageReference Include="{package}" Version="[{escape(version)}]" /></ItemGroup>
</Project>''', encoding='utf-8')
        (root / 'Program.cs').write_text(f'''using AwAUI.Localization;
{f'using {package};' if fmt else ''}
using var source = {source};
using var manager = new LocalizationManager(new System.Globalization.CultureInfo("en"));
manager.AddSource(source);
if (manager.T("key") != "ok") throw new System.Exception("Translation failed");
''', encoding='utf-8')
        subprocess.run(['dotnet', 'build', '-m:1', '-v:q'], cwd=root, check=True)
        assets = json.loads((root / 'obj/project.assets.json').read_text(encoding='utf-8-sig'))
        for tfm in ('net10.0', 'net11.0'):
            actual = {x for x in assets['targets'][tfm] if x.startswith(core)}
            if actual != {f'{core}/{version}', f'{package}/{version}'}:
                raise RuntimeError(f'{package} {tfm}: unexpected packages {actual}')
            subprocess.run(['dotnet', f'bin/Debug/{tfm}/Check.dll'], cwd=root, check=True)
            print(package, tfm, 'OK', flush=True)


if __name__ == '__main__':
    if len(sys.argv) != 3:
        sys.exit('usage: verify-localization-packages.py LOCAL_FEED VERSION')
    for name, expression in SOURCES.items():
        verify(Path(sys.argv[1]).resolve(), sys.argv[2], name, expression)
