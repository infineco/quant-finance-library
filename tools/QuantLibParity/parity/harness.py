"""Builds and runs the C# harness (InFine side)."""
import json
import os
import platform
import subprocess

HERE = os.path.dirname(os.path.abspath(__file__))
TOOL_DIR = os.path.dirname(HERE)
PROJECT = os.path.join(TOOL_DIR, "harness", "QuantLibParity.Harness.csproj")


class HarnessError(RuntimeError):
    """The harness failed to build or to run (an infrastructure problem, not a parity gap)."""


def is_arm64():
    """True when this host runs arm64 processes: Hybridizer.Runtime.CUDAImports cannot load there."""
    return platform.machine().lower() in ("arm64", "aarch64")


class Harness:
    """Runs ``QuantLibParity.Harness <area> ...`` and reads back the JSON it writes.

    Files for an area live in ``<out_dir>/<area>/``: ``inputs.json`` (written by the area's Python side, when it
    generates its own cases) and ``infine.json`` (the harness output).
    """

    def __init__(self, out_dir, dotnet="dotnet", configuration="Release", skip_ls=False, force_ls=False):
        self.out_dir, self.dotnet, self.configuration = out_dir, dotnet, configuration
        self.skip_ls = skip_ls or (is_arm64() and not force_ls)
        self.skip_ls_reason = ("arm64 host: Hybridizer.Runtime.CUDAImports does not load in an arm64 process"
                               if is_arm64() else "--skip-ls")
        self._dll = None

    def build(self):
        cmd = [self.dotnet, "build", PROJECT, "-c", self.configuration, "--nologo", "-v", "quiet", "-clp:ErrorsOnly"]
        print("+ " + " ".join(cmd), flush=True)
        p = subprocess.run(cmd, capture_output=True, text=True)
        if p.returncode != 0:
            raise HarnessError("harness build failed:\n" + p.stdout[-4000:] + p.stderr[-2000:])

    def _find_dll(self):
        if self._dll is None:
            self._dll = os.path.join(TOOL_DIR, "harness", "bin", self.configuration, "net8.0",
                                     "QuantLibParity.Harness.dll")
            if not os.path.exists(self._dll):
                raise HarnessError(f"{self._dll} not found: run without --no-build first")
        return self._dll

    def area_dir(self, area):
        d = os.path.join(self.out_dir, area)
        os.makedirs(d, exist_ok=True)
        return d

    def run(self, area, inputs=None):
        """Run one area; ``inputs`` (JSON-serialisable) is written to inputs.json and passed to the harness."""
        d = self.area_dir(area)
        out_path = os.path.join(d, "infine.json")
        cmd = [self.dotnet, self._find_dll(), area, out_path]
        if inputs is not None:
            in_path = os.path.join(d, "inputs.json")
            with open(in_path, "w") as f:
                json.dump(inputs, f)
            cmd.append(in_path)
        if self.skip_ls:
            cmd.append("--skip-ls")
        print("+ " + " ".join(cmd), flush=True)
        p = subprocess.run(cmd, capture_output=True, text=True)
        if p.returncode != 0:
            raise HarnessError(f"harness failed for area {area}:\n{p.stdout[-3000:]}\n{p.stderr[-3000:]}")
        with open(out_path) as f:
            return json.load(f)
