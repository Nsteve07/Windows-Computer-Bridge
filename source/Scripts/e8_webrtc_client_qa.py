import argparse
import json
import subprocess
import sys
import time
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


def main() -> int:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    parser = argparse.ArgumentParser(description="E8 WebRTC Client QA for WindowsComputerBridge.")
    parser.add_argument("--exe", required=True)
    parser.add_argument("--evidence", required=True)
    args = parser.parse_args()

    evidence = Path(args.evidence)
    evidence.mkdir(parents=True, exist_ok=True)
    client = BridgeClient(args.exe)
    
    try:
        # 1. Iniciar servidor WebRTC en el bridge
        webrtc = client.invoke("start_webrtc_stream", {"fps": 5}, timeout=30)
        write_json(evidence / "01_start_webrtc_stream.json", webrtc)
        
        url = webrtc.get("result", {}).get("url")
        if not url:
            print("Failed to get WebRTC stream URL")
            return 1
            
        print(f"WebRTC Stream started at: {url}")

        # 2. Iniciar navegador CDP para probar WebRTC
        browser = client.invoke("cdp_start_browser", {"headless": False}, timeout=30)
        write_json(evidence / "02_cdp_start_browser.json", browser)

        # 3. Navegar a la página WebRTC servida por el bridge
        nav = client.invoke("cdp_navigate", {"url": url}, timeout=30)
        write_json(evidence / "03_cdp_navigate.json", nav)
        
        print("Navigated to WebRTC Player, waiting for connection and frames...")
        
        # 4. Esperar y evaluar si la imagen recibe datos del DataChannel
        frames_received = False
        final_status = ""
        img_src_len = 0
        
        for attempt in range(10):
            time.sleep(1.0)
            
            # Evaluar el texto del estatus ("connected", "frame ...")
            eval_status = client.invoke("cdp_eval", {"expression": "document.getElementById('status').textContent"}, timeout=10)
            
            try:
                status_text = eval_status.get("result", {}).get("cdpResponse", {}).get("result", {}).get("result", {}).get("value", "")
            except Exception:
                status_text = ""
                
            final_status = status_text
            
            # Evaluar el tamaño del data URI de la imagen para asegurar que llegó un frame válido
            eval_img = client.invoke("cdp_eval", {"expression": "document.getElementById('frame').src.length"}, timeout=10)
            try:
                img_src_len = int(eval_img.get("result", {}).get("cdpResponse", {}).get("result", {}).get("result", {}).get("value", 0))
            except Exception:
                img_src_len = 0
                
            print(f"Attempt {attempt+1}: Status='{status_text}', Image Src Length={img_src_len}")
            
            if "frame" in status_text and img_src_len > 1000:
                frames_received = True
                break

        # 5. Tomar screenshot de evidencia del player WebRTC en acción
        screenshot = client.invoke("cdp_screenshot", {}, timeout=10)
        if screenshot.get("ok"):
            import base64
            b64 = screenshot.get("result", {}).get("result", {}).get("base64", "")
            if not b64:
                b64 = screenshot.get("result", {}).get("base64", "")
            if b64:
                (evidence / "webrtc_player_screenshot.png").write_bytes(base64.b64decode(b64))

        # 6. Detener streams y navegador
        client.invoke("stop_webrtc_stream", {}, timeout=10)
        
        report = {
            "status": "passed" if frames_received else "failed",
            "phase": "E8",
            "description": "WebRTC client QA using CDP browser automation.",
            "final_player_status": final_status,
            "final_image_length": img_src_len,
            "frames_received": frames_received,
            "evidence_dir": str(evidence),
        }
        write_json(evidence / "final_report.json", report)
        print(json.dumps(report, indent=2, ensure_ascii=False))
        return 0 if report["status"] == "passed" else 1
    finally:
        try:
            client.invoke("stop_webrtc_stream", {}, timeout=5)
            # The bridge closes CDP on exit.
        except Exception:
            pass
        client.close()


if __name__ == "__main__":
    sys.exit(main())
