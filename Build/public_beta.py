"""Release policy for public beta payloads, including inherited component files."""
from pathlib import PurePosixPath


def development_file(name):
    path = PurePosixPath(name.replace(chr(92), "/").casefold())
    if any(part in {"source", "src", "tests", ".git", "obj"} for part in path.parts):
        return True
    if path.suffix in {".cs", ".csproj", ".sln", ".slnx", ".fsproj", ".vbproj", ".pdb"}:
        return True
    if path.suffix in {".zip", ".7z", ".rar"} and "source" in path.name:
        return True
    return str(path) in {"programs/station/readme_for_codex.txt", "programs/station/manifest.sha256"}


def check_public_paths(names):
    forbidden = [name for name in names if development_file(name)]
    if forbidden:
        raise ValueError("Development files in public beta: " + ", ".join(forbidden[:10]))
