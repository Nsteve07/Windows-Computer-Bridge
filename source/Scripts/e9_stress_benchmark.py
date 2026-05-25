import time
import requests
import statistics
import json
import argparse
from colorama import init, Fore

init(autoreset=True)

import subprocess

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
            return {"ok": "error" not in response, "result": response}
        return {"ok": False, "error": "timeout"}

    def close(self):
        self.process.terminate()

def benchmark(port: int, endpoint: str, iterations: int):
    url = f"http://127.0.0.1:{port}/{endpoint}"
    print(f"{Fore.CYAN}Starting benchmark against {url} ({iterations} iterations)...")
    
    latencies = []
    successes = 0
    failures = 0
    
    for i in range(iterations):
        start_time = time.perf_counter()
        try:
            resp = requests.get(url, timeout=5.0)
            elapsed = (time.perf_counter() - start_time) * 1000.0
            
            if resp.status_code == 200:
                latencies.append(elapsed)
                successes += 1
            else:
                failures += 1
                
        except requests.exceptions.RequestException as e:
            failures += 1
            
    print(f"\n{Fore.GREEN}--- Results for {endpoint} ---")
    print(f"Total Requests: {iterations}")
    print(f"Successful: {successes}")
    print(f"Failed: {failures}")
    
    if latencies:
        print(f"Min Latency: {min(latencies):.2f} ms")
        print(f"Max Latency: {max(latencies):.2f} ms")
        print(f"Mean Latency: {statistics.mean(latencies):.2f} ms")
        if len(latencies) > 1:
            print(f"Median Latency: {statistics.median(latencies):.2f} ms")
            print(f"Std Dev: {statistics.stdev(latencies):.2f} ms")
            
def main():
    parser = argparse.ArgumentParser(description="Stress benchmark tool for WindowsComputerBridge")
    parser.add_argument("--iterations", type=int, default=100, help="Number of requests per endpoint")
    parser.add_argument("--exe", required=True, help="Path to WindowsComputerBridge.exe")
    args = parser.parse_args()
    
    client = BridgeClient(args.exe)
    try:
        print(f"{Fore.YELLOW}Starting stream via MCP...")
        res = client.invoke("start_stream", {"port": 5000, "fps": 10})
        print(f"start_stream response: {json.dumps(res, indent=2)}")
        if not res["ok"]:
            print("Failed to start stream")
            return
        
        try:
            content_text = res["result"]["result"]["content"][0]["text"]
            payload = json.loads(content_text)
            # base_url is something like "http://127.0.0.1:5001/"
            base_url = payload.get("base_url", "")
            if base_url:
                actual_port = int(base_url.split(":")[2].strip("/"))
            else:
                actual_port = 5000
        except Exception as e:
            print(f"Warning: could not parse actual port, defaulting to 5000: {e}")
            actual_port = 5000
            
        print(f"Using port: {actual_port}")
        benchmark(actual_port, "semantic-state", args.iterations)
        benchmark(actual_port, "latest-frame", args.iterations)
    finally:
        client.invoke("stop_stream", {})
        client.close()
    
if __name__ == "__main__":
    main()
