import subprocess
import json
import time
import argparse
import sys

class BridgeClient:
    def __init__(self, exe_path):
        self.process = subprocess.Popen(
            [exe_path],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            bufsize=1
        )
        self.message_id = 0

    def invoke(self, tool_name, args):
        self.message_id += 1
        request = {
            "jsonrpc": "2.0",
            "id": self.message_id,
            "method": "tools/call",
            "params": {
                "name": tool_name,
                "arguments": args
            }
        }
        self.process.stdin.write(json.dumps(request) + "\r\n")
        self.process.stdin.flush()

        import threading
        result = [None]
        
        def read_loop():
            while True:
                line = self.process.stdout.readline()
                if not line:
                    break
                try:
                    response = json.loads(line)
                    if response.get("id") == self.message_id:
                        if "result" in response and "content" in response["result"]:
                            content = response["result"]["content"]
                            if len(content) > 0 and content[0]["type"] == "text":
                                result[0] = json.loads(content[0]["text"])
                        else:
                            result[0] = response
                        break
                except Exception:
                    pass
        
        t = threading.Thread(target=read_loop)
        t.start()
        t.join(timeout=10.0)
        return result[0]

    def close(self):
        self.process.terminate()

def run_dry_run(exe_path, target, spawn_cmd, frames=5):
    print(f"Starting Safe E2E Runner (Dry-Run mode) against: {target}")
    client = BridgeClient(exe_path)

    try:
        # 1. Spawn target app
        target_process = subprocess.Popen([spawn_cmd])
        time.sleep(2) # wait for window to appear
        steps = []
        for step in range(frames):
            print(f"\n--- STEP {step+1}/{frames} ---")
            # Perceive
            print("Perceiving state...")
            state = client.invoke("desktop.perceive", {})
            
            if not state:
                print("Failed to perceive state.")
                break
                
            steps.append(state)
            
            # Decide
            active_window = state.get("active_window", {})
            title = active_window.get("title", "")
            print(f"Active Window: {title}")
            
            if target.lower() not in title.lower():
                print(f"Warning: Active window '{title}' does not match target '{target}'. Will perceive anyway.")
                # We do not continue, we allow it to perceive just for debugging

                
            elements = state.get("interactive_elements", [])
            print(f"Found {len(elements)} interactive elements.")
            
            # Find a target to "click"
            # We look for something with high confidence
            target_el = None
            for el in elements:
                if el.get("confidence", 0) > 0.85:
                    target_el = el
                    break

            if not target_el:
                print("Safety Triggered: No valid high-confidence target found.")
                continue
                
            print(f"Decision: Would click on {target_el['type']} '{target_el.get('text', '')}' (confidence: {target_el.get('confidence')})")
            print(f"Coordinates: {target_el.get('bbox')}")
            
            # In Dry-Run, we DO NOT ACT. 
            print("[DRY-RUN] Skipping actual click.")
            
            # Sleep to simulate reading/processing
            time.sleep(1)
            
        with open("steps.jsonl", "w") as f:
            for s in steps:
                f.write(json.dumps(s) + "\n")
        print("\nSaved report to steps.jsonl")

    finally:
        client.close()
        try:
            target_process.terminate()
        except:
            pass

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Safe E2E Runner for Windows Computer Bridge")
    parser.add_argument("--exe", required=True, help="Path to WindowsComputerBridge.exe")
    parser.add_argument("--dry-run", action="store_true", help="Do not execute actions, only observe")
    parser.add_argument("--target", required=True, help="Target window title substring to interact with")
    parser.add_argument("--spawn", required=False, help="Executable to spawn before starting")
    parser.add_argument("--frames", type=int, default=5, help="Number of frames to observe")
    args = parser.parse_args()
    
    if args.dry_run:
        run_dry_run(args.exe, args.target, args.spawn, args.frames)
    else:
        print("ERROR: Only --dry-run is permitted until safely validated.")
