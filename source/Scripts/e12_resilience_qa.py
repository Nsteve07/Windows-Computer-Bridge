import json
import hashlib
import os
import re
import subprocess
import sys

BRIDGE_EXE = r"src\WindowsComputerBridge\bin\Release\net10.0-windows10.0.26100.0\WindowsComputerBridge.exe"

def sha256(path):
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest().upper()

def main():
    print("Testing E12 via Stdin/Stdout JSON-RPC (MCP Native)...")
    if not os.path.exists(BRIDGE_EXE):
        print(f"Fallo: no existe el Bridge compilado: {BRIDGE_EXE}")
        sys.exit(1)

    mcp_proc = subprocess.Popen(
        [BRIDGE_EXE],
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True
    )
    
    payload = {
        "jsonrpc": "2.0",
        "id": 1,
        "method": "tools/call",
        "params": {
            "name": "engine.run_declarative_flow",
            "arguments": {
                "locator": {
                    "type": "ocr",
                    "text": "IMPOSSIBLE_TEXT_123456789"
                },
                "action": "hover"
            }
        }
    }
    
    print(f"Enviando: {json.dumps(payload)}")
    mcp_proc.stdin.write(json.dumps(payload) + "\n")
    mcp_proc.stdin.flush()
    
    response_line = mcp_proc.stdout.readline()
    print(f"Respuesta Bridge: {response_line.strip()}")
    
    try:
        resp_json = json.loads(response_line)
        if "error" in resp_json:
            error_code = resp_json["error"].get("code")
            error_msg = resp_json["error"].get("message")
            if error_code != -32000:
                print(f"Fallo: código JSON-RPC inesperado: {error_code}. Mensaje: {error_msg}")
                sys.exit(1)

            print(f"Error controlado recibido. Código: {error_code}, Mensaje: {error_msg}")
            match = re.search(r"Fixture saved to (.+?\.png)\s*$", error_msg or "")
            if not match:
                print("Fallo: no se encontró ruta PNG de fixture en el mensaje.")
                sys.exit(1)

            fixture_png = match.group(1)
            fixture_json = os.path.splitext(fixture_png)[0] + ".json"
            if not os.path.exists(fixture_png):
                print(f"Fallo: el PNG de fixture no existe: {fixture_png}")
                sys.exit(1)
            if not os.path.exists(fixture_json):
                print(f"Fallo: el JSON de fixture no existe: {fixture_json}")
                sys.exit(1)

            print("Fixture forense generado y verificado en disco.")
            print(f"Fixture PNG: {fixture_png}")
            print(f"Fixture PNG SHA256: {sha256(fixture_png)}")
            print(f"Fixture JSON: {fixture_json}")
            print(f"Fixture JSON SHA256: {sha256(fixture_json)}")
        else:
            print("Fallo: El puente no retornó un error RPC, retornó éxito inesperadamente.")
            sys.exit(1)
    except Exception as e:
        print(f"Fallo al parsear respuesta JSON: {e}")
        sys.exit(1)
    finally:
        mcp_proc.terminate()

if __name__ == "__main__":
    main()
