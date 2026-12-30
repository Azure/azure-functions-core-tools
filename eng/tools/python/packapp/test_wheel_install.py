import importlib.util
import pathlib
import stat
import zipfile

import pytest


def _load_packapp_module():
    mod_path = pathlib.Path(__file__).with_name("__main__.py")
    spec = importlib.util.spec_from_file_location("packapp_main", mod_path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def _make_paths(base: pathlib.Path):
    paths = {
        "prefix": str(base),
        "purelib": str(base / "purelib"),
        "scripts": str(base / "scripts"),
        "headers": str(base / "headers"),
        "data": str(base / "data"),
    }
    for key in ("purelib", "scripts", "headers", "data"):
        pathlib.Path(paths[key]).mkdir(parents=True, exist_ok=True)
    return paths


def test_wheel_install_extracts_valid_members(tmp_path):
    packapp = _load_packapp_module()
    whl = tmp_path / "demo-1.0.0-py3-none-any.whl"
    with zipfile.ZipFile(whl, "w") as zf:
        zf.writestr("demo/__init__.py", "VALUE = 1\n")
        zf.writestr("demo-1.0.0.dist-info/METADATA", "Name: demo\n")
        zf.writestr("demo-1.0.0.data/scripts/run-demo", "#!/bin/sh\n")
        zf.writestr("demo-1.0.0.data/headers/demo.h", "// header\n")
        zf.writestr("demo-1.0.0.data/share/readme.txt", "ok\n")

    target = tmp_path / "dest"
    paths = _make_paths(target)
    packapp.Wheel(str(whl)).install(paths, None)

    assert (target / "purelib/demo/__init__.py").read_text() == "VALUE = 1\n"
    assert (target / "purelib/demo-1.0.0.dist-info/METADATA").exists()
    assert (target / "scripts/run-demo").exists()
    assert (target / "headers/demo.h").exists()
    assert (target / "data/share/readme.txt").read_text() == "ok\n"


@pytest.mark.parametrize(
    "bad_member",
    [
        "../outside.py",
        "demo/../../outside.py",
        "/abs/path.py",
        "demo\\nested.py",
        "C:drive.py",
        "demo-1.0.0.data/scripts/../../outside.sh",
    ],
)
def test_wheel_install_rejects_invalid_member_paths(tmp_path, bad_member):
    packapp = _load_packapp_module()
    whl = tmp_path / "demo-1.0.0-py3-none-any.whl"
    with zipfile.ZipFile(whl, "w") as zf:
        zf.writestr(bad_member, "data")

    paths = _make_paths(tmp_path / "dest")
    with pytest.raises(ValueError):
        packapp.Wheel(str(whl)).install(paths, None)


def test_wheel_install_rejects_symlink_entries(tmp_path):
    packapp = _load_packapp_module()
    whl = tmp_path / "demo-1.0.0-py3-none-any.whl"
    with zipfile.ZipFile(whl, "w") as zf:
        info = zipfile.ZipInfo("demo/link")
        info.external_attr = (stat.S_IFLNK | 0o777) << 16
        zf.writestr(info, "/etc/hosts")

    paths = _make_paths(tmp_path / "dest")
    with pytest.raises(ValueError):
        packapp.Wheel(str(whl)).install(paths, None)
