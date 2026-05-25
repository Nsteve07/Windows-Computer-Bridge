import argparse
import json
import subprocess
import sys
import time
import urllib.request
from pathlib import Path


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


def main() -> int:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    parser = argparse.ArgumentParser(description="E6 MJPEG/WebRTC stream smoke for WindowsComputerBridge.")
    parser.add_argument("--exe", required=True)
    parser.add_argument("--evidence", required=True)
    args = parser.parse_args()

    evidence = Path(args.evidence)
    evidence.mkdir(parents=True, exist_ok=True)
    client = BridgeClient(args.exe)
    try:
        start = client.invoke("start_stream", {"fps": 5, "semanticIntervalMs": 250}, timeout=30)
        write_json(evidence / "01_start_stream.json", start)
        time.sleep(2.0)
        status = client.invoke("stream_status", {}, timeout=30)
        write_json(evidence / "02_stream_status.json", status)

        result = status.get("result", {})
        latest_url = result.get("latest_frame_url") or result.get("latestFrameUrl")
        semantic_url = result.get("semantic_state_url") or result.get("semanticStateUrl")
        health_url = result.get("health_url") or result.get("healthUrl")

        latest_bytes = fetch_bytes(latest_url) if latest_url else b""
        (evidence / "latest-frame.png").write_bytes(latest_bytes)
        semantic_bytes = fetch_bytes(semantic_url) if semantic_url else b"{}"
        (evidence / "semantic-state.json").write_bytes(semantic_bytes)
        health_bytes = fetch_bytes(health_url) if health_url else b"{}"
        (evidence / "health.json").write_bytes(health_bytes)

        webrtc = client.invoke("start_webrtc_stream", {"fps": 2, "semanticIntervalMs": 500}, timeout=30)
        write_json(evidence / "03_start_webrtc_stream.json", webrtc)
        time.sleep(1.0)
        stop_webrtc = client.invoke("stop_webrtc_stream", {}, timeout=30)
        write_json(evidence / "04_stop_webrtc_stream.json", stop_webrtc)
        stop_stream = client.invoke("stop_stream", {}, timeout=30)
        write_json(evidence / "05_stop_stream.json", stop_stream)

        health = json.loads(health_bytes.decode("utf-8", errors="replace") or "{}")
        semantic = json.loads(semantic_bytes.decode("utf-8", errors="replace") or "{}")
        report = {
            "status": "passed" if start.get("ok") and status.get("ok") and len(latest_bytes) > 1000 and semantic and webrtc.get("ok") and stop_stream.get("ok") else "failed",
            "phase": "E6",
            "description": "MJPEG latest-frame, semantic-state, health, and WebRTC server smoke.",
            "latest_frame_bytes": len(latest_bytes),
            "health_status": health.get("status"),
            "health_fps": health.get("fps"),
            "semantic_status": semantic.get("status"),
            "webrtc_status": webrtc.get("result", {}).get("status") if webrtc.get("ok") else None,
            "evidence_dir": str(evidence),
        }
        write_json(evidence / "final_report.json", report)
        print(json.dumps(report, indent=2, ensure_ascii=False))
        return 0 if report["status"] == "passed" else 1
    finally:
        try:
            client.invoke("stop_webrtc_stream", {}, timeout=5)
            client.invoke("stop_stream", {}, timeout=5)
        except Exception:
            pass
        client.close()


if __name__ == "__main__":
    sys.exit(main())
