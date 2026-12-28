"""Regression tests for ZIP output accidentally placed inside an app bundle."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
import zipfile

SCRIPT = Path(__file__).with_name("archive-app.py")


class ArchiveOutputBoundaryTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="nashi-archive-boundary-")
        self.addCleanup(self.temp.cleanup)
        self.folder = Path(self.temp.name)
        self.app = self.folder / "Nashi.app"
        contents = self.app / "Contents"
        contents.mkdir(parents=True)
        (contents / "Info.plist").write_bytes(b"synthetic plist")
        (contents / "sample.txt").write_text("synthetic input", encoding="utf-8")

    def run_archive(self, output):
        return subprocess.run(
            [sys.executable, str(SCRIPT), str(self.app), str(output)],
            capture_output=True, text=True, encoding="utf-8",
        )

    def test_case_alias_of_bundle_is_rejected_before_creation(self):
        alias = self.folder / "nashi.app"
        if not alias.exists() or not alias.samefile(self.app):
            self.skipTest("requires a case-insensitive filesystem")
        output = alias / "Contents" / "release.zip"
        result = self.run_archive(output)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("outside the app bundle", result.stderr)
        self.assertFalse(output.exists())

    def test_output_parent_alias_is_checked_by_identity(self):
        from unittest.mock import patch
        import runpy

        alias = self.folder / "alias"
        alias.mkdir()
        output = alias / "release.zip"
        # Simulate distinct spellings of one directory even on case-sensitive CI.
        def same_directory(a, b):
            return a == alias.resolve() and b == self.app.resolve()

        with (
            patch.object(sys, "argv", [str(SCRIPT), str(self.app), str(output)]),
            patch.object(Path, "samefile", autospec=True, side_effect=same_directory),
        ):
            with self.assertRaisesRegex(SystemExit, "outside the app bundle"):
                runpy.run_path(str(SCRIPT))
        self.assertFalse(output.exists())

    def test_output_alias_of_bundle_subdirectory_is_rejected_before_creation(self):
        from unittest.mock import patch
        import runpy

        contents = self.app / "Contents"
        alias = self.folder / "alias"
        alias.mkdir()
        alias_subdirectory = alias / "subdirectory"
        alias_subdirectory.mkdir()
        (contents / "subdirectory").mkdir()
        samefile = Path.samefile

        def same_directory(a, b):
            if a == alias.resolve():
                return samefile(contents, b)
            return samefile(a, b)

        # Simulate a second filesystem name for a bundle subdirectory,
        # without performing privileged mount operations.
        for output in (alias / "release.zip", alias_subdirectory / "release.zip"):
            with (
                self.subTest(output=output),
                patch.object(sys, "argv", [str(SCRIPT), str(self.app), str(output)]),
                patch.object(Path, "samefile", autospec=True, side_effect=same_directory),
            ):
                with self.assertRaisesRegex(SystemExit, "outside the app bundle"):
                    runpy.run_path(str(SCRIPT))
                self.assertFalse(output.exists())

    def test_archive_outside_bundle_contains_only_app_files(self):
        output = self.folder / "Nashi.zip"
        result = self.run_archive(output)
        self.assertEqual(result.returncode, 0, result.stderr + result.stdout)
        with zipfile.ZipFile(output) as archive:
            names = set(archive.namelist())
        self.assertIn("Nashi.app/Contents/Info.plist", names)
        self.assertIn("Nashi.app/Contents/sample.txt", names)
        self.assertNotIn("Nashi.app/Nashi.zip", names)

    def test_output_inside_bundle_is_rejected_before_writing(self):
        output = self.app / "Nashi.zip"
        result = self.run_archive(output)
        self.assertNotEqual(result.returncode, 0, "must reject self-inclusion")
        self.assertFalse(output.exists(), "refused archive must not be created")

    def test_output_nested_inside_bundle_is_rejected_before_writing(self):
        output = self.app / "Contents" / "release.zip"
        result = self.run_archive(output)
        self.assertNotEqual(result.returncode, 0, "must reject nested self-inclusion")
        self.assertFalse(output.exists(), "refused archive must not be created")


if __name__ == "__main__":
    unittest.main()
