"""Compare only the public crawler surface and its authoring dependencies. Never write either tree."""
import argparse
import hashlib
import json
from pathlib import Path

DEPENDENCIES=("ko_terms", "lily_cdn", "lily_images", "lily_display", "connect_existing_translations",
              "observed_text_routes", "update_pipeline")
EXTENSIONS={".py", ".cs", ".csproj", ".config", ".json", ".md"}

def digest(path):
    return hashlib.sha256(path.read_bytes().replace(b"\r\n",b"\n")).hexdigest()

def compare(pc, checkout):
    a,b = pc/"tools", checkout/"tools"
    if not all((x/"crawler/translation_queue.py").is_file() for x in (a,b)):
        raise ValueError("pass project roots, not the tools subdirectories")
    files={p.relative_to(b) for p in (b/"crawler").rglob("*") if p.is_file()
           and not {"bin","obj","__pycache__"}.intersection(p.relative_to(b).parts)
           and p.suffix.lower() in EXTENSIONS}
    files.update(Path(f+".py") for f in DEPENDENCIES)
    # Report related tests separately. The PC runner never imports release tests.
    tests={p for p in files if p.match("test_*.py")}
    files.difference_update(tests)
    tests.update(p.relative_to(b) for p in b.glob("test_*.py")
                 if (b/"crawler"/p.name[5:]).is_file() or p.stem[5:] in DEPENDENCIES)
    test_differences={p.as_posix(): "missing_local" if not (a/p).is_file() else "different"
                      for p in sorted(tests) if not (a/p).is_file() or digest(a/p)!=digest(b/p)}
    mismatches={}
    fingerprint=hashlib.sha256()
    for path in sorted(files):
        if not (b/path).is_file():
            mismatches[path.as_posix()]="missing_checkout"
            continue
        expected=digest(b/path)
        fingerprint.update((path.as_posix()+" "+expected+"\n").encode())
        if not (a/path).is_file():
            mismatches[path.as_posix()]="missing_local"
        elif digest(a/path)!=expected:
            mismatches[path.as_posix()]="different"
    return dict(checked=len(files),checkout_fingerprint=fingerprint.hexdigest(),
                tests_checked=len(tests),test_differences=test_differences,
                differences=mismatches, source_aligned=not mismatches, tests_aligned=not test_differences,
                aligned=not (mismatches or test_differences))

if __name__=="__main__":
    arg=argparse.ArgumentParser(description=__doc__)
    arg.add_argument("--pc",type=Path,required=True)
    arg.add_argument("--checkout",type=Path,required=True)
    report=compare(**vars(arg.parse_args()))
    print(json.dumps(report, indent=2))
    raise SystemExit(0 if report["aligned"] else 1)
