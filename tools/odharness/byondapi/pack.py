"""Make the OpenDreamByondApi .nupkg of nuget-local/ from a shim build. See README.md.

    python -I pack.py <shim clone> <version> [--linux <libbyond.so>]
<shim clone>: OpenDreamByondApi with OpenDreamByondApi-516.1674.patch applied, built with `cargo build --release`.
Without --linux the package keeps the linux-x64 libbyond.so of OpenDreamByondApi 1.0.0 (from the NuGet cache).
"""
import sys, zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[2]
a = sys.argv[1:]
shim, version = Path(a[0]), a[1]
linux = Path(a[a.index("--linux") + 1]) if "--linux" in a else None
old = Path.home() / ".nuget/packages/opendreambyondapi/1.0.0/opendreambyondapi.1.0.0.nupkg"

nuspec = f"""<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd">
  <metadata>
    <id>OpenDreamByondApi</id>
    <version>{version}</version>
    <authors>OpenDream</authors>
    <requireLicenseAcceptance>false</requireLicenseAcceptance>
    <license type="expression">MIT</license>
    <projectUrl>https://opendre.am/</projectUrl>
    <description>The Rust library used by OpenDream to transfer control of byondapi functions to C#. Local build with the BYOND 516.1674 functions (tools/odharness/byondapi).</description>
    <tags>OpenDream DM</tags>
  </metadata>
</package>
"""
content_types = """<?xml version="1.0" encoding="utf-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml" /><Default Extension="nuspec" ContentType="application/octet" /><Default Extension="dll" ContentType="application/octet" /><Default Extension="so" ContentType="application/octet" /></Types>"""

out = REPO / "nuget-local" / f"opendreambyondapi.{version}.nupkg"
out.parent.mkdir(exist_ok=True)
with zipfile.ZipFile(old) as z:
    old_linux = z.read("runtimes/linux-x64/native/libbyond.so")
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    z.writestr("[Content_Types].xml", content_types)
    z.writestr("OpenDreamByondApi.nuspec", nuspec)
    z.write(shim / "target/release/byondcore.dll", "runtimes/win-x64/native/byondcore.dll")
    if linux:
        z.write(linux, "runtimes/linux-x64/native/libbyond.so")
    else:
        z.writestr("runtimes/linux-x64/native/libbyond.so", old_linux)
print(out, out.stat().st_size)
