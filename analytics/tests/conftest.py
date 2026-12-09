"""Make the repository-local analytics package importable for pytest entry points."""

import os
import sys
from pathlib import Path


REPOSITORY_ROOT = Path(__file__).resolve().parents[2]
os.environ.setdefault("ANALYTICS_API_KEY", "test-key-" + ("x" * 48))
os.environ.setdefault("ANALYTICS_ENVIRONMENT", "Development")
if str(REPOSITORY_ROOT) not in sys.path:
    sys.path.insert(0, str(REPOSITORY_ROOT))
