"""Compare MCP tool discovery on the local build with declarations and documentation."""
import argparse
import json
from pathlib import Path
import re
import subprocess


def catalog(exe):
    with subprocess.Popen([str(exe)], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          encoding="utf-8") as server:
        def rpc(method, params, number):
            request = dict(jsonrpc="2.0", id=number, method=method, params=params)
            print(json.dumps(request), file=server.stdin, flush=True)
            response = json.loads(server.stdout.readline())
            if "error" in response:
                raise RuntimeError(response["error"])
            return response["result"]
        try:
            rpc("initialize", dict(protocolVersion="2025-06-18", capabilities={},
                                   clientInfo=dict(name="catalog-audit", version="1")), 1)
            return rpc("tools/list", {}, 2)["tools"]
        finally:
            server.stdin.close()


def audit(root, exe):
    entries = catalog(exe)
    listed = {t["name"] for t in entries}
    docs = (root/"docs/mcp.md").read_text(encoding="utf8")
    declarations = {}
    for path in sorted((root/"tools/Compositor.Mcp").glob("EditorTools.*.cs")):
        source = path.read_text(encoding="utf-8-sig")
        # Only identifier constants, excluding example calls in XML comments.
        names = re.findall(r'^\s*(?:public|private|internal) const string \w+\s*=\s*"(editor_\w+)"', source, re.M)
        for name in names:
            declarations.setdefault(name, []).append(path.name)
    return dict(server=str(exe), listed=sorted(listed), duplicates=len(entries)-len(listed),
                requiredLiveRevision=sorted(t["name"] for t in entries
                                            if "revision" in t["inputSchema"].get("required", [])),
                notMentionedInMcpDoc=sorted(n for n in listed if n not in docs),
                declaredButNotListed={n: paths for n, paths in declarations.items() if n not in listed},
                scope="Declaration scan covers editor_* constants in EditorTools.*.cs. Listing is not an execution test.")


if __name__ == "__main__":
    root = Path(__file__).resolve().parents[1]
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--exe", type=Path)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    exe = args.exe or next((root/"tools/Compositor.Mcp/bin/Debug").glob("*/Compositor.Mcp.exe"))
    report = audit(root, exe.resolve())
    data = json.dumps(report, indent=2, ensure_ascii=False)
    if args.output:
        args.output.write_text(data, encoding="utf8")
    else:
        print(data)
