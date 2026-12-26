"""Package the downloadable Slogs marketplace from its reviewed source files."""

import json
from pathlib import Path
import zipfile


root = Path(__file__).resolve().parents[1]
plugin = root / "plugins/slogs-llm-wiki"
manifests = [".codex-plugin/plugin.json", ".github/plugin/plugin.json", ".claude-plugin/plugin.json"]
versions = {json.loads((plugin / name).read_text(encoding="utf-8"))["version"] for name in manifests}
if len(versions) != 1:
    raise ValueError("All three host manifests must declare the same release version.")
version = versions.pop()
guide = root / "docs/llm-wiki-plugins.ko.md"
filename = f"slogs-llm-wiki-{version}.zip"
if f"https://slogs.dev/downloads/{filename}" not in guide.read_text(encoding="utf-8"):
    raise ValueError("The installation guide must link to this release.")

files = [root / ".agents/plugins/marketplace.json", root / ".claude-plugin/marketplace.json", guide]
files += [plugin / name for name in [*manifests, "hooks/codex.json", "hooks/copilot.json", "hooks/claude.json", "hooks/corrections.mjs", "hooks/rules.mjs"]]
# The packaged inputs are text. Git may check them out with CRLF on Windows.
payloads = {path.relative_to(root).as_posix(): path.read_bytes().replace(b"\r\n", b"\n") for path in files}
output = root / "src/Slogs/wwwroot/downloads" / filename
output.parent.mkdir(parents=True, exist_ok=True)
if output.exists():
    with zipfile.ZipFile(output) as previous:
        previous_runtime = {name: previous.read(name) for name in previous.namelist()
                            if not name.startswith("docs/")}
    current_runtime = {name: content for name, content in payloads.items()
                       if not name.startswith("docs/")}
    if previous_runtime != current_runtime:
        raise ValueError(f"Plugin files changed for released version {version}. Bump all three manifests.")

temporary = output.with_suffix(".zip.tmp")
with zipfile.ZipFile(temporary, "w") as package:
    for name, content in sorted(payloads.items()):
        entry = zipfile.ZipInfo(name)
        entry.create_system = 3
        entry.external_attr = 0o100644 << 16
        package.writestr(entry, content, compress_type=zipfile.ZIP_DEFLATED)
with zipfile.ZipFile(temporary) as package:
    if {name: package.read(name) for name in package.namelist()} != payloads:
        raise ValueError("Packaged files do not match the release sources.")
temporary.replace(output)
print(output.relative_to(root))
