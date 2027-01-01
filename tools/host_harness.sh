#!/bin/sh
exec /usr/bin/python3 -I -S - "$0" "$@" <<'PY'
import argparse
from contextlib import contextmanager, suppress
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import re
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import time


def positive(value):
    if not re.fullmatch(r"[0-9]+", value) or int(value) < 1:
        raise argparse.ArgumentTypeError("requires a positive integer")
    return int(value)


parser = argparse.ArgumentParser(
    prog=Path(sys.argv[1]).name, allow_abbrev=False,
    description="Build the Viewer on request and run UI tours from a private copy.",
    epilog="Write tour, viewer+tour, or build+tour and an optional size to Build/.harness/request.",
)
parser.add_argument("repo", metavar="REPO_DIR", nargs="?",
                    help="checkout to watch (defaults to HARNESS_REPO or the script's parent checkout)")
parser.add_argument("--once", action="store_true", help="check once for a request")
parser.add_argument("--poll-seconds", type=positive, default=1, metavar="N")
parser.add_argument("--timeout", type=positive, default=210, metavar="N")
parser.add_argument("--build-timeout", type=positive, default=900, metavar="N")
args = parser.parse_args(sys.argv[2:])
repo = Path(args.repo or os.environ.get("HARNESS_REPO") or Path(sys.argv[1]).resolve().parent.parent).resolve()
build = repo / "Build"
harness = build / ".harness"
runs = harness / "runs"
player_log = harness / "Player.log"
viewer = "Liftoff Earth"
app = build / (viewer + ".app")
dir_flags = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW
file_flags = os.O_NOFOLLOW | os.O_NONBLOCK
entries = ("request", "request.active", "out", "runs", "build.log", "Player.log", "status", "done")
common_environment = {key: os.environ[key] for key in
                      ("HOME", "USER", "LOGNAME", "TMPDIR", "LANG", "LC_ALL", "GOOGLE_MAPS_KEY") if key in os.environ}
build_environment = dict(common_environment, **{key: os.environ[key] for key in
                       ("UNITY", "GAME_ROOT", "LIFTOFF_VIEWER_ARCH") if key in os.environ})
build_environment["PATH"] = "/usr/local/share/dotnet:/opt/homebrew/bin:/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin"
tour_environment = dict(common_environment, PATH="/usr/bin:/bin:/usr/sbin:/sbin")
stopping = False


class UnsafePath(ValueError):
    pass


def request_stop(signum, frame):
    global stopping
    stopping = True


def executable(bundle):
    for directory in (bundle, bundle / "Contents", bundle / "Contents/MacOS"):
        if directory.is_symlink() or not directory.is_dir():
            raise UnsafePath(f"expected a real directory at {directory}")
    binary = bundle / "Contents/MacOS" / viewer
    if binary.is_symlink() or not binary.is_file() or not os.access(binary, os.X_OK):
        raise UnsafePath(f"expected a regular executable at {binary}")
    return binary


def entry_info(fd, name):
    with suppress(FileNotFoundError):
        return os.stat(name, dir_fd=fd, follow_symlinks=False)


def check_paths(fd, *, allow_request_link=False):
    if (build.is_symlink() or harness.is_symlink()
            or harness.resolve() != build.resolve() / ".harness"
            or build.resolve() != build
            or not harness.is_dir()
            or not os.path.samestat(harness.lstat(), os.fstat(fd))):
        raise UnsafePath("Build/.harness must be a real directory inside Build")
    for name in entries:
        info = entry_info(fd, name)
        if info is None or (allow_request_link and name == "request"):
            continue
        if stat.S_ISLNK(info.st_mode):
            raise UnsafePath(f"refusing symlink at Build/.harness/{name}")
        if name in ("out", "runs"):
            if not stat.S_ISDIR(info.st_mode):
                raise UnsafePath(f"Build/.harness/{name} must be a directory")
        elif not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
            raise UnsafePath(f"expected a regular file at Build/.harness/{name}")


@contextmanager
def open_harness(create=False):
    if create and not build.exists():
        with suppress(FileExistsError):
            os.mkdir(build)
    build_fd = os.open(build, dir_flags)
    try:
        if create:
            with suppress(FileExistsError):
                os.mkdir(".harness", dir_fd=build_fd)
        fd = os.open(".harness", dir_flags, dir_fd=build_fd)
        try:
            check_paths(fd, allow_request_link=True)
            yield fd
        finally:
            os.close(fd)
    finally:
        os.close(build_fd)


@contextmanager
def open_regular(fd, name, flags):
    file_fd = os.open(name, flags | file_flags, 0o600, dir_fd=fd)
    try:
        info = os.fstat(file_fd)
        if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
            raise UnsafePath(f"expected a regular file at Build/.harness/{name}")
        yield file_fd
    finally:
        os.close(file_fd)


def write_file(fd, name, data):
    check_paths(fd, allow_request_link=True)
    with open_regular(fd, name, os.O_WRONLY | os.O_CREAT) as file_fd:
        # Check link count on the opened file before truncating its inode.
        os.ftruncate(file_fd, 0)
        with os.fdopen(file_fd, "wb", closefd=False) as stream:
            stream.write(data)
        os.fsync(file_fd)


def read_request(fd):
    check_paths(fd, allow_request_link=True)
    info = entry_info(fd, "request")
    if info is None:
        return None, None
    if stat.S_ISLNK(info.st_mode):
        os.unlink("request", dir_fd=fd)
        return None, "request is a symlink"
    if stat.S_ISDIR(info.st_mode):
        raise UnsafePath("request must be a file")
    if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
        os.unlink("request", dir_fd=fd)
        return None, "request must be a regular file"
    os.replace("request", "request.active", src_dir_fd=fd, dst_dir_fd=fd)
    check_paths(fd, allow_request_link=True)
    with open_regular(fd, "request.active", os.O_RDONLY) as file_fd:
        with os.fdopen(file_fd, "rb", closefd=False) as stream:
            data = stream.read(129)
    if len(data) > 128:
        return None, "request exceeds 128 bytes"
    lines = data.removesuffix(b"\n").split(b"\n")
    if lines[0] not in (b"tour", b"viewer+tour", b"build+tour") or len(lines) > 2:
        return None, "expected tour, viewer+tour, or build+tour and an optional size"
    if len(lines) == 1:
        return ("1280x720", lines[0].decode("ascii")), None
    size = lines[1]
    if re.fullmatch(rb"[0-9]{3,4}x[0-9]{3,4}", size):
        width, height = map(int, size.split(b"x"))
        if 640 <= width <= 3840 and 480 <= height <= 2160:
            return (size.decode("ascii"), lines[0].decode("ascii")), None
    return None, "invalid window size"


@contextmanager
def open_dir(fd, name):
    child_fd = os.open(name, dir_flags, dir_fd=fd)
    try:
        yield child_fd
    finally:
        os.close(child_fd)


def scan_dir(fd, label, *, clean=False):
    for name in os.listdir(fd):
        info = os.stat(name, dir_fd=fd, follow_symlinks=False)
        if stat.S_ISLNK(info.st_mode):
            raise UnsafePath(f"refusing symlink inside {label}")
        if stat.S_ISDIR(info.st_mode):
            with open_dir(fd, name) as child_fd:
                scan_dir(child_fd, label, clean=clean)
            if clean:
                os.rmdir(name, dir_fd=fd)
        elif not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
            raise UnsafePath(f"{label} entries must be regular files with one link")
        elif clean:
            os.unlink(name, dir_fd=fd)


@contextmanager
def open_runs(fd):
    check_paths(fd)
    if entry_info(fd, "out") is not None:
        with open_dir(fd, "out") as legacy_fd:
            scan_dir(legacy_fd, "Build/.harness/out")
    with suppress(FileExistsError):
        os.mkdir("runs", dir_fd=fd)
    with open_dir(fd, "runs") as runs_fd:
        scan_dir(runs_fd, "Build/.harness/runs")
        yield runs_fd


def create_run(runs_fd):
    base = datetime.now(timezone.utc).strftime("run_%Y%m%d_%H%M%S_%f_") + str(os.getpid())
    run_id = base
    suffix = 0
    while True:
        try:
            os.mkdir(run_id, dir_fd=runs_fd)
            break
        except FileExistsError:
            suffix += 1
            run_id = f"{base}_{suffix}"
    try:
        previous = sorted(name for name in os.listdir(runs_fd)
                          if name != run_id and re.fullmatch(r"run_[0-9]{8}_[0-9]{6}_[0-9]{6}_[0-9]+(?:_[0-9]+)?", name)
                          and stat.S_ISDIR(os.stat(name, dir_fd=runs_fd, follow_symlinks=False).st_mode))
    except OSError as error:
        print(f"Cannot list old tours: {error}", file=sys.stderr)
        return run_id
    for name in previous[:-9]:
        try:
            with open_dir(runs_fd, name) as old_fd:
                scan_dir(old_fd, "Build/.harness/runs", clean=True)
            os.rmdir(name, dir_fd=runs_fd)
        except OSError as error:
            print(f"Cannot prune {name}: {error}", file=sys.stderr)
    return run_id


def latest_run(run_fd):
    with suppress(OSError, UnsafePath):
        info = entry_info(run_fd, "latest_run.txt")
        if info is None or not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or info.st_size > 128:
            return None
        with open_regular(run_fd, "latest_run.txt", os.O_RDONLY) as marker_fd:
            marker = os.read(marker_fd, 129)
        if len(marker) <= 128 and re.fullmatch(rb"r_[0-9]{8}_[0-9]{6}(?:_[0-9]+)?(?:\r?\n)?", marker):
            name = marker.rstrip().decode("ascii")
            with open_dir(run_fd, name):
                return name
    return None


def stop_group(process, *, graceful):
    with suppress(ProcessLookupError):
        if graceful:
            os.killpg(process.pid, signal.SIGTERM)
            # Give the group time to stop before reaping its leader and releasing the group ID.
            time.sleep(0.25)
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except PermissionError:
            # macOS can return EPERM for a group left with only exited processes.
            if process.poll() is None:
                raise
    process.wait()


def run_tour(fd, pinned, size, mode, run_dir, run_fd):
    write_file(fd, "Player.log", b"")
    write_file(fd, "status", f"running mode={mode}\n".encode())
    check_paths(fd)
    if not os.path.samestat(run_dir.lstat(), os.fstat(run_fd)):
        raise UnsafePath("tour output directory changed before launch")
    scan_dir(run_fd, "Build/.harness/runs")
    if stopping:
        return None, False
    try:
        process = subprocess.Popen(
            [str(pinned), "-ui-tour", str(run_dir), "-ui-tour-size", size, "-logFile", str(player_log)],
            cwd=pinned.parents[3], env=tour_environment, stdin=subprocess.DEVNULL, start_new_session=True,
        )
    except OSError as error:
        print(f"Cannot start pinned Viewer: {error}", file=sys.stderr)
        return 127, False
    deadline = time.monotonic() + args.timeout
    while not stopping:
        try:
            return process.wait(timeout=0.1), False
        except subprocess.TimeoutExpired:
            if time.monotonic() >= deadline:
                stop_group(process, graceful=False)
                return 124, True
    stop_group(process, graceful=True)
    return None, False


def build_viewer(fd, mode):
    script = repo / "build.sh"
    try:
        script_info = script.lstat()
    except FileNotFoundError:
        script_info = None
    if (script_info is None or not stat.S_ISREG(script_info.st_mode) or script_info.st_nlink != 1
            or not script.resolve().is_relative_to(repo)):
        raise UnsafePath("build.sh must be a regular file inside the checkout")
    with open_runs(fd):
        write_file(fd, "build.log", b"")
    with open_regular(fd, "build.log", os.O_WRONLY) as log_fd:
        command = ["/bin/sh", str(script)]
        if mode == "viewer+tour":
            command.append("--viewer-only")
        try:
            process = subprocess.Popen(command, cwd=repo, env=build_environment, stdin=subprocess.DEVNULL,
                                       stdout=log_fd, stderr=log_fd, start_new_session=True)
        except OSError as error:
            print(f"Cannot start build: {error}", file=sys.stderr)
            return 127, False
        deadline = time.monotonic() + args.build_timeout
        while not stopping:
            try:
                return process.wait(timeout=0.1), False
            except subprocess.TimeoutExpired:
                if time.monotonic() >= deadline:
                    stop_group(process, graceful=True)
                    return 124, True
        stop_group(process, graceful=True)
        return None, False


def pin_viewer():
    executable(app)
    cache = Path.home() / "Library/Caches/liftoff-ui-harness"
    cache.mkdir(mode=0o700, parents=True, exist_ok=True)
    if cache.is_symlink() or cache.resolve().is_relative_to(repo):
        raise UnsafePath(f"expected a host-private cache at {cache}")
    cache = cache.resolve()
    info = cache.stat()
    if info.st_uid != os.getuid() or info.st_mode & 0o022:
        raise UnsafePath(f"cache must be owned and writable only by the host user: {cache}")
    cache.chmod(0o700)
    private = Path(tempfile.mkdtemp(prefix="viewer-", dir=cache))
    try:
        os.chmod(private, 0o700)
        snapshot = private / app.name
        subprocess.run(["/usr/bin/ditto", str(app), str(snapshot)], env=tour_environment, check=True)
        pinned = executable(snapshot)
        for directory, subdirs, files in os.walk(snapshot, followlinks=False):
            for name in subdirs + files:
                path = Path(directory) / name
                if path.is_symlink() and not path.resolve().is_relative_to(snapshot.resolve()):
                    raise UnsafePath(f"pinned Viewer contains an external symlink at {path.relative_to(snapshot)}")
        return pinned, private
    except (OSError, UnsafePath, subprocess.CalledProcessError):
        shutil.rmtree(private, ignore_errors=True)
        raise


def serve(pinned, private):
    try:
        with open_harness(create=True) as fd:
            write_file(fd, "status", b"idle\n")
        print(f"Watcher ready. Write tour, viewer+tour, or build+tour and an optional size to {harness / 'request'}", flush=True)
        if pinned is None:
            print("No Viewer is built yet. Use viewer+tour or build+tour for the first request.", flush=True)
        while not stopping:
            with open_harness() as fd:
                if entry_info(fd, "request") is not None:
                    try:
                        check_paths(fd, allow_request_link=True)
                        request, error = read_request(fd)
                        size, mode = request if request else (None, None)
                        tour_exit, build_exit, timed_out = None, None, False
                        run_id = run_subdir = out = None
                        if not error and size is not None:
                            try:
                                if mode in ("viewer+tour", "build+tour"):
                                    write_file(fd, "status", f"running mode={mode}\n".encode())
                                    build_exit, timed_out = build_viewer(fd, mode)
                                    if build_exit == 0:
                                        pinned, fresh_private = pin_viewer()
                                        if private is not None:
                                            shutil.rmtree(private, ignore_errors=True)
                                        private = fresh_private
                                    else:
                                        error = "build timed out; see build.log" if timed_out else f"build failed with exit {build_exit}; see build.log"
                                if not error and not stopping and pinned is None:
                                    error = "Viewer is not built. Submit viewer+tour or build+tour first."
                                if not error and not stopping:
                                    with open_runs(fd) as runs_fd:
                                        run_id = create_run(runs_fd)
                                        out = runs / run_id
                                        with open_dir(runs_fd, run_id) as run_fd:
                                            tour_exit, timed_out = run_tour(fd, pinned, size, mode, out, run_fd)
                                            run_subdir = latest_run(run_fd)
                                            if run_subdir:
                                                out = out / run_subdir
                            except (OSError, UnsafePath, subprocess.CalledProcessError) as problem:
                                error = str(problem)
                        if not stopping and (size is not None or error):
                            result = {"mode": "invalid" if request is None else mode, "size": size,
                                      "exit_code": build_exit if build_exit not in (None, 0) else (2 if error else tour_exit),
                                      "build_exit": build_exit, "build_log": str(harness / "build.log"), "tour_exit": tour_exit,
                                      "timed_out": timed_out, "timestamp": datetime.now(timezone.utc).isoformat(),
                                      "run_id": run_id, "runs_dir": str(runs),
                                      "out_dir": str(out) if out else None,
                                      "report_path": str(out / "report.json") if out else None,
                                      "player_log": str(player_log)}
                            if run_subdir:
                                result["run_subdir"] = run_subdir
                            if error:
                                result["error"] = error
                            write_file(fd, "done", (json.dumps(result, indent=2) + "\n").encode("utf-8"))
                    finally:
                        check_paths(fd, allow_request_link=True)
                        with suppress(FileNotFoundError):
                            os.unlink("request.active", dir_fd=fd)
                        write_file(fd, "status", b"idle\n")
            if args.once:
                break
            deadline = time.monotonic() + args.poll_seconds
            while not stopping and time.monotonic() < deadline:
                time.sleep(min(0.1, max(0, deadline - time.monotonic())))
    finally:
        if private is not None:
            shutil.rmtree(private, ignore_errors=True)


for signum in (signal.SIGINT, signal.SIGTERM):
    signal.signal(signum, request_stop)
private = None
try:
    if build.is_symlink() or (build.exists() and not build.is_dir()):
        raise UnsafePath(f"expected a real directory at {build}")
    if app.exists() or app.is_symlink():
        try:
            pinned, private = pin_viewer()
        except (OSError, subprocess.CalledProcessError) as error:
            print(f"Cannot pin the existing Viewer: {error}", file=sys.stderr, flush=True)
            pinned = private = None
    else:
        pinned = private = None
    if not stopping:
        serve(pinned, private)
    elif private is not None:
        shutil.rmtree(private, ignore_errors=True)
except (OSError, UnsafePath, subprocess.CalledProcessError) as error:
    parser.exit(2, f"Watcher stopped: {error}\n")
PY
