"""Common paths for regression and read-only diagnostics. Never import the live app."""
import importlib.machinery
import importlib.util
import sys
from pathlib import Path

WORK = Path(__file__).resolve().parents[1]
SRC = WORK / 'src'
BUILD = WORK / 'build'
BUILD.mkdir(exist_ok=True)
sys.path.insert(0, str(SRC))

import pulse
import tracepulse
import lifecycle

def load_launcher():
    loader = importlib.machinery.SourceFileLoader('launch', str(SRC / 'CodexPulse.pyw'))
    module = importlib.util.module_from_spec(importlib.util.spec_from_loader(loader.name, loader))
    loader.exec_module(module)
    return module
