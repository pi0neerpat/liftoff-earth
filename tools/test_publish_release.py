"""Self-checks for tools/publish_release.sh."""
import pathlib
import shutil
import subprocess
import tempfile
import unittest
import zipfile

REPO = pathlib.Path(__file__).resolve().parent.parent
SCRIPT = REPO / "tools" / "publish_release.sh"


class PublishReleaseTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = pathlib.Path(self.tmp.name)
        self.tag = "v0.0.1-test"
        self.stage = REPO / "dist" / f"release-{self.tag}"
        if self.stage.exists():
            shutil.rmtree(self.stage)

        self.dll = self.root / "LiftoffPassthru.Liftoff.dll"
        self.dll.write_bytes(b"MZ-mock-plugin")

        self.app = self.root / "Liftoff Earth.app"
        macos = self.app / "Contents" / "MacOS"
        macos.mkdir(parents=True)
        exe = macos / "Liftoff Earth"
        exe.write_bytes(b"mock-viewer-binary")
        exe.chmod(0o755)
        (self.app / "Contents" / "Info.plist").write_text(
            '<?xml version="1.0"?><plist version="1.0"><dict><key>CFBundleName</key><string>Liftoff Earth</string></dict></plist>'
        )

    def tearDown(self):
        if self.stage.exists():
            shutil.rmtree(self.stage)
        self.tmp.cleanup()

    def test_dry_run_stages_clean_archives_without_bepinex_loader(self):
        res = subprocess.run(
            [
                str(SCRIPT),
                self.tag,
                "--dry-run",
                "--app",
                str(self.app),
                "--dll",
                str(self.dll),
            ],
            capture_output=True,
            text=True,
        )
        self.assertEqual(res.returncode, 0, msg=f"stdout:\n{res.stdout}\nstderr:\n{res.stderr}")
        self.assertIn("gh release create", res.stdout)

        plugin_zip = self.stage / f"LiftoffEarth-{self.tag}-plugin.zip"
        self.assertTrue(plugin_zip.is_file())
        with zipfile.ZipFile(plugin_zip) as zf:
            names = sorted(n for n in zf.namelist() if not n.endswith("/"))
        self.assertEqual(
            names,
            sorted([
                "BepInEx/plugins/LiftoffEarth/LiftoffPassthru.Liftoff.dll",
                "LICENSE",
                "README.md",
            ]),
        )
        for name in names:
            low = name.lower()
            self.assertNotIn("winhttp", low)
            self.assertNotIn("doorstop", low)
            self.assertNotIn("run_bepinex", low)
            self.assertNotIn("bepinex/core", low)

        mac_zips = list(self.stage.glob(f"LiftoffEarth-{self.tag}-viewer-macos-*.zip"))
        self.assertEqual(len(mac_zips), 1, f"expected one macOS zip, got {mac_zips}")

        sums = self.stage / "SHA256SUMS.txt"
        self.assertTrue(sums.is_file())
        sums_text = sums.read_text()
        self.assertIn(plugin_zip.name, sums_text)
        self.assertIn(mac_zips[0].name, sums_text)

    def test_secret_scan_fails_closed_on_fake_google_api_key(self):
        # Construct pattern dynamically so static scanners do not flag this test file.
        fake_key = "AIza" + ("0" * 35)
        (self.app / "Contents" / "config.json").write_text(f'{{"googleMapsKey": "{fake_key}"}}')
        res = subprocess.run(
            [
                str(SCRIPT),
                self.tag,
                "--dry-run",
                "--app",
                str(self.app),
                "--dll",
                str(self.dll),
            ],
            capture_output=True,
            text=True,
        )
        self.assertNotEqual(res.returncode, 0, "expected secret scan to fail closed")
        self.assertIn("SECURITY SCAN FAILED", res.stderr)
        self.assertFalse(list(self.stage.glob(f"LiftoffEarth-{self.tag}-viewer-macos-*.zip")))


if __name__ == "__main__":
    unittest.main()
