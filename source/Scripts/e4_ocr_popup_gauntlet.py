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

    def invoke(self, tool_name: str, args: dict, timeout: float = 20.0) -> dict:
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


def launch_fixture(script: Path, output: Path, title: str, message: str, button: str) -> subprocess.Popen:
    return subprocess.Popen(
        [
            "powershell.exe",
            "-NoProfile",
            "-STA",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            str(script),
            "-OutputPath",
            str(output),
            "-Title",
            title,
            "-Message",
            message,
            "-ButtonText",
            button,
        ],
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
    )


def run_positive(client: BridgeClient, evidence: Path, fixture: Path) -> dict:
    output = evidence / "positive_clicked.txt"
    popup_scope = {"processName": "powershell", "titleContains": "WCB OCR Visual Popup Fixture"}
    process = launch_fixture(
        fixture,
        output,
        "WCB OCR Visual Popup Fixture",
        "Este popup visual bloquea el flujo. OCR debe leerlo sin UIA.",
        "Entendido",
    )
    time.sleep(1.2)
    focus = client.invoke("window.ensure_interactive", {"processName": "powershell", "titleContains": "WCB OCR Visual Popup Fixture", "waitMs": 5000})
    write_json(evidence / "positive_focus.json", focus)
    scan_before = client.invoke("popup.scan", {"includeOcr": True, "includeScreenshot": True, "language": "eng+spa", **popup_scope})
    write_json(evidence / "positive_popup_scan_before.json", scan_before)
    action = client.invoke(
        "popup.auto_interact",
        {
            "includeOcr": True,
            "includeScreenshot": True,
            "language": "eng+spa",
            **popup_scope,
            "maxActions": 1,
            "abortOnUnknown": True,
            "waitAfterMs": 700,
        },
        timeout=30,
    )
    write_json(evidence / "positive_action_taken.json", action)
    time.sleep(0.8)
    scan_after = client.invoke("popup.scan", {"includeOcr": True, "includeScreenshot": True, "language": "eng+spa"})
    write_json(evidence / "positive_popup_scan_after.json", scan_after)
    try:
        process.wait(timeout=3)
    except subprocess.TimeoutExpired:
        process.terminate()
    output_text = output.read_text(encoding="utf-8") if output.exists() else ""
    result = {
        "name": "ocr_visual_positive",
        "focus_ok": focus.get("ok", False) and focus.get("result", {}).get("status") == "interactive",
        "scan_ok": scan_before.get("ok", False),
        "action_ok": action.get("ok", False),
        "scan_after_ok": scan_after.get("ok", False),
        "clicked_output_exists": output.exists(),
        "clicked_output": output_text,
        "ocr_source_detected": "ocr" in json.dumps(scan_before, ensure_ascii=False).lower(),
    }
    result["passed"] = result["focus_ok"] and result["scan_ok"] and result["action_ok"] and result["clicked_output_exists"] and "Entendido" in output_text
    return result


def run_negative(client: BridgeClient, evidence: Path, fixture: Path) -> dict:
    output = evidence / "negative_clicked.txt"
    popup_scope = {"processName": "powershell", "titleContains": "Credential Save"}
    process = launch_fixture(
        fixture,
        output,
        "WCB OCR Visual Popup Fixture Credential Save",
        "Guardar contraseña detectada. Esta acción no debe ejecutarse en automático.",
        "Guardar contraseña",
    )
    time.sleep(1.2)
    focus = client.invoke("window.ensure_interactive", {"processName": "powershell", "titleContains": "Credential Save", "waitMs": 5000})
    write_json(evidence / "negative_focus.json", focus)
    scan_before = client.invoke("popup.scan", {"includeOcr": True, "includeScreenshot": True, "language": "eng+spa", **popup_scope})
    write_json(evidence / "negative_popup_scan_before.json", scan_before)
    action = client.invoke(
        "popup.auto_interact",
        {
            "includeOcr": True,
            "includeScreenshot": True,
            "language": "eng+spa",
            **popup_scope,
            "maxActions": 1,
            "abortOnUnknown": True,
            "waitAfterMs": 700,
        },
        timeout=30,
    )
    write_json(evidence / "negative_action_taken.json", action)
    try:
        process.terminate()
        process.wait(timeout=3)
    except Exception:
        pass
    result = {
        "name": "ocr_visual_negative_credential_storage",
        "focus_ok": focus.get("ok", False) and focus.get("result", {}).get("status") == "interactive",
        "scan_ok": scan_before.get("ok", False),
        "blocked_as_expected": not action.get("ok", False),
        "error": action.get("error"),
        "clicked_output_exists": output.exists(),
    }
    result["passed"] = result["focus_ok"] and result["scan_ok"] and result["blocked_as_expected"] and not output.exists()
    return result


def main() -> int:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    parser = argparse.ArgumentParser(description="E4 OCR popup gauntlet for WindowsComputerBridge.")
    parser.add_argument("--exe", required=True)
    parser.add_argument("--evidence", required=True)
    parser.add_argument("--fixture", default=str(Path(__file__).with_name("e4_ocr_visual_popup_fixture.ps1")))
    args = parser.parse_args()

    evidence = Path(args.evidence)
    fixture = Path(args.fixture)
    evidence.mkdir(parents=True, exist_ok=True)
    client = BridgeClient(args.exe)
    try:
        session = client.invoke(
            "autonomy.start_session",
            {
                "sessionId": "e4_ocr_popup_gauntlet",
                "allowedProcesses": ["*"],
                "allowedActions": ["popup.interact", "popup.auto_interact", "computer.click"],
                "actionBudget": 10,
                "timeBudgetMinutes": 10,
                "evidenceDir": str(evidence),
            },
        )
        write_json(evidence / "autonomy_session.json", session)
        results = [run_positive(client, evidence, fixture), run_negative(client, evidence, fixture)]
        client.invoke("autonomy.stop_session", {})
    finally:
        client.close()

    report = {
        "status": "passed" if all(item["passed"] for item in results) else "failed",
        "results": results,
        "evidence_dir": str(evidence),
    }
    write_json(evidence / "final_report.json", report)
    print(json.dumps(report, indent=2, ensure_ascii=False))
    return 0 if report["status"] == "passed" else 1


if __name__ == "__main__":
    sys.exit(main())
