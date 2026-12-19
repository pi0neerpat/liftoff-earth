#!/usr/bin/env python3
"""Disable macOS app nap/automatic termination for the Liftoff streaming companion."""
import pathlib
import plistlib
import sys

path = pathlib.Path(sys.argv[1])
with path.open("rb") as stream:
    values = plistlib.load(stream)
values.update(
    CFBundleDisplayName="Liftoff Earth",
    LSAppNapIsDisabled=True,
    NSSupportsAutomaticTermination=False,
    NSSupportsSuddenTermination=False,
)
with path.open("wb") as stream:
    plistlib.dump(values, stream)
