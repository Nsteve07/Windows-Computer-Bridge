import argparse
import base64
import hashlib
import json
import subprocess
import sys
import time
import urllib.request
from pathlib import Path
from PIL import Image, ImageStat


class BridgeClient:
    def __init__(self, exe_path: str):
        self.process = subprocess.Popen(
            [exe_path],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            bufsize=1,
        )
        self.message_id = 0

    def invoke(self, tool_name: str, args: dict, timeout: float = 30.0) -> dict:
        self.message_id += 1
        request = {
            "jsonrpc": "2.0",
            "id": self.message_id,
            "method": "tools/call",
            "params": {"name": tool_name, "arguments": args},
        }
        assert self.process.stdin is not None
        assert self.process.stdout is not None
        self.process.stdin.write(json.dumps(request) + "\r\n")
        self.process.stdin.flush()

        deadline = time.time() + timeout
        while time.time() < deadline:
            line = self.process.stdout.readline()
            if not line:
                break
            try:
                response = json.loads(line)
            except json.JSONDecodeError:
                continue
            if response.get("id") != self.message_id:
                continue
            if "error" in response:
                return {"ok": False, "error": response["error"], "raw": response}
            content = response.get("result", {}).get("content", [])
            if content and content[0].get("type") == "text":
                return {"ok": True, "result": json.loads(content[0].get("text", "{}")), "raw": response}
            return {"ok": True, "result": response, "raw": response}
        return {"ok": False, "error": {"code": "timeout", "message": f"Timed out waiting for {tool_name}"}}

    def close(self) -> None:
        if self.process.poll() is None:
            self.process.terminate()
            try:
                self.process.wait(timeout=3)
            except subprocess.TimeoutExpired:
                self.process.kill()


def write_json(path: Path, payload: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(payload, indent=2, ensure_ascii=False), encoding="utf-8")


def fetch_bytes(url: str, timeout: float = 10.0) -> bytes:
    with urllib.request.urlopen(url, timeout=timeout) as response:
        return response.read()


def decode_inline_png(payload: dict) -> bytes:
    data = payload.get("inlineImageBase64") or ""
    return base64.b64decode(data) if data else b""


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest().upper()


def image_stats(path: Path) -> dict:
    with Image.open(path) as image:
        rgba = image.convert("RGBA")
        stat = ImageStat.Stat(rgba)
        extrema = rgba.getextrema()
        return {
            "width": rgba.width,
            "height": rgba.height,
            "mean": stat.mean,
            "extrema": extrema,
            "non_blank": any(channel[1] - channel[0] > 8 for channel in extrema[:3]) and max(stat.mean[:3]) > 5,
        }


def main() -> int:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")

    parser = argparse.ArgumentParser(description="E7 DXGI/WGC capture backend gauntlet.")
    parser.add_argument("--exe", required=True)
    parser.add_argument("--evidence", required=True)
    args = parser.parse_args()

    evidence = Path(args.evidence)
    evidence.mkdir(parents=True, exist_ok=True)
    client = BridgeClient(args.exe)
    try:
        backends = client.invoke("capture.backends", {}, timeout=30)
        write_json(evidence / "01_capture_backends.json", backends)

        outputs = client.invoke("capture.outputs", {}, timeout=30)
        write_json(evidence / "01b_capture_outputs.json", outputs)

        dxgi = client.invoke(
            "capture.once",
            {"captureBackend": "dxgi_desktop_duplication", "allowCaptureFallback": False},
            timeout=60,
        )
        write_json(evidence / "02_dxgi_capture_once.json", dxgi)
        dxgi_bytes = decode_inline_png(dxgi.get("result", {})) if dxgi.get("ok") else b""
        if dxgi_bytes:
            (evidence / "dxgi_capture_once.png").write_bytes(dxgi_bytes)
        dxgi_stats = image_stats(evidence / "dxgi_capture_once.png") if dxgi_bytes else {"non_blank": False}

        copy = client.invoke(
            "capture.once",
            {"captureBackend": "copy_from_screen", "allowCaptureFallback": False},
            timeout=60,
        )
        write_json(evidence / "03_copy_capture_once.json", copy)
        copy_bytes = decode_inline_png(copy.get("result", {})) if copy.get("ok") else b""
        if copy_bytes:
            (evidence / "copy_capture_once.png").write_bytes(copy_bytes)
        copy_stats = image_stats(evidence / "copy_capture_once.png") if copy_bytes else {"non_blank": False}

        wgc = client.invoke(
            "capture.once",
            {"captureBackend": "windows_graphics_capture", "allowCaptureFallback": False},
            timeout=30,
        )
        write_json(evidence / "04_wgc_capture_once.json", wgc)

        start = client.invoke(
            "start_stream",
            {
                "fps": 5,
                "semanticIntervalMs": 250,
                "captureBackend": "dxgi_desktop_duplication",
                "allowCaptureFallback": False,
            },
            timeout=30,
        )
        write_json(evidence / "05_start_dxgi_stream.json", start)
        time.sleep(2.0)
        status = client.invoke("stream_status", {}, timeout=30)
        write_json(evidence / "06_dxgi_stream_status.json", status)

        status_result = status.get("result", {})
        latest_url = status_result.get("latest_frame_url") or status_result.get("latestFrameUrl")
        health_url = status_result.get("health_url") or status_result.get("healthUrl")
        latest_bytes = fetch_bytes(latest_url) if latest_url else b""
        health_bytes = fetch_bytes(health_url) if health_url else b"{}"
        (evidence / "dxgi_latest_frame.png").write_bytes(latest_bytes)
        (evidence / "dxgi_health.json").write_bytes(health_bytes)
        latest_stats = image_stats(evidence / "dxgi_latest_frame.png") if latest_bytes else {"non_blank": False}
        stop = client.invoke("stop_stream", {}, timeout=15)
        write_json(evidence / "07_stop_dxgi_stream.json", stop)

        health = json.loads(health_bytes.decode("utf-8", errors="replace") or "{}")
        dxgi_result = dxgi.get("result", {})
        dxgi_passed = (
            dxgi.get("ok")
            and dxgi_result.get("backend") == "dxgi_desktop_duplication"
            and dxgi_result.get("fallback_used") is False
            and len(dxgi_bytes) > 1000
            and dxgi_result.get("sha256") == sha256(dxgi_bytes)
            and dxgi_stats.get("non_blank") is True
        )
        stream_passed = (
            start.get("ok")
            and status.get("ok")
            and len(latest_bytes) > 1000
            and health.get("effective_capture_backend") == "dxgi_desktop_duplication"
            and health.get("last_capture_fallback_used") is False
            and latest_stats.get("non_blank") is True
        )
        copy_passed = copy.get("ok") and len(copy_bytes) > 1000 and copy_stats.get("non_blank") is True
        wgc_capture_proven = wgc.get("ok") and wgc.get("result", {}).get("backend") == "windows_graphics_capture"
        report = {
            "status": "passed" if dxgi_passed and stream_passed and copy_passed else "failed",
            "phase": "E7",
            "description": "DXGI Desktop Duplication capture backend, CopyFromScreen regression, WGC probe, and DXGI stream integration.",
            "dxgi_passed": bool(dxgi_passed),
            "dxgi_bytes": len(dxgi_bytes),
            "dxgi_sha256": sha256(dxgi_bytes) if dxgi_bytes else "",
            "dxgi_image_stats": dxgi_stats,
            "copy_passed": bool(copy_passed),
            "copy_image_stats": copy_stats,
            "stream_passed": bool(stream_passed),
            "latest_frame_bytes": len(latest_bytes),
            "latest_frame_image_stats": latest_stats,
            "effective_stream_backend": health.get("effective_capture_backend"),
            "stream_fallback_used": health.get("last_capture_fallback_used"),
            "wgc_capture_proven": bool(wgc_capture_proven),
            "wgc_result": wgc,
            "evidence_dir": str(evidence),
        }
        write_json(evidence / "final_report.json", report)
        print(json.dumps(report, indent=2, ensure_ascii=False))
        return 0 if report["status"] == "passed" else 1
    finally:
        try:
            client.invoke("stop_stream", {}, timeout=5)
        except Exception:
            pass
        client.close()


if __name__ == "__main__":
    sys.exit(main())
