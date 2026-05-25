import argparse
import json
import os
import subprocess
import threading
import time
import sys
import base64
from pathlib import Path
from openai import OpenAI

class BridgeClient:
    def __init__(self, exe_path):
        self.process = subprocess.Popen(
            [exe_path],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            bufsize=1,
        )
        self.message_id = 0
        self.responses = {}
        self.stderr_lines = []
        self.lock = threading.Lock()
        self.reader = threading.Thread(target=self._read_stdout, daemon=True)
        self.err_reader = threading.Thread(target=self._read_stderr, daemon=True)
        self.reader.start()
        self.err_reader.start()

    def _read_stdout(self):
        while True:
            line = self.process.stdout.readline()
            if not line:
                break
            try:
                response = json.loads(line)
            except json.JSONDecodeError:
                continue
            response_id = response.get("id")
            if response_id is not None:
                with self.lock:
                    self.responses[response_id] = response

    def _read_stderr(self):
        while True:
            line = self.process.stderr.readline()
            if not line:
                break
            self.stderr_lines.append(line.rstrip())
            self.stderr_lines = self.stderr_lines[-20:]

    def invoke(self, tool_name, args, timeout=15.0):
        self.message_id += 1
        message_id = self.message_id
        request = {
            "jsonrpc": "2.0",
            "id": message_id,
            "method": "tools/call",
            "params": {"name": tool_name, "arguments": args},
        }
        if self.process.stdin is None:
            raise RuntimeError("Bridge stdin is unavailable.")
        self.process.stdin.write(json.dumps(request) + "\r\n")
        self.process.stdin.flush()

        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            with self.lock:
                response = self.responses.pop(message_id, None)
            if response is not None:
                return self._decode_tool_response(tool_name, response)
            if self.process.poll() is not None:
                stderr = "\n".join(self.stderr_lines)
                raise RuntimeError(f"Bridge exited. stderr={stderr}")
            time.sleep(0.02)
        raise RuntimeError(f"Timed out waiting for {tool_name}")

    def _decode_tool_response(self, tool_name, response):
        if "error" in response:
            raise RuntimeError(f"JSON-RPC error: {response['error']}")
        result = response.get("result", {})
        content = result.get("content", [])
        if content and content[0].get("type") == "text":
            text = content[0].get("text", "")
            try:
                return json.loads(text)
            except json.JSONDecodeError:
                return {"raw_text": text}
        return response

    def close(self):
        if self.process.poll() is None:
            self.process.terminate()

def encode_image_base64(image_path):
    with open(image_path, "rb") as image_file:
        return base64.b64encode(image_file.read()).decode('utf-8')

def build_uia_dom(elements):
    dom_lines = []
    for el in elements:
        eid = el.get("id", "")
        etype = el.get("type", "")
        text = el.get("text", "")
        visible = el.get("visible", False)
        if not visible or not eid:
            continue
        line = f"<{etype} id=\"{eid}\" text=\"{text}\" />"
        dom_lines.append(line)
    return "\n".join(dom_lines)

def run_agent(exe_path, target_app, task_description):
    api_key = os.environ.get("OPENAI_API_KEY")
    if not api_key:
        print("ERROR: OPENAI_API_KEY environment variable is missing.")
        return

    client = OpenAI(api_key=api_key)
    bridge = BridgeClient(exe_path)

    try:
        # Spawn target if provided
        if target_app:
            print(f"Spawning target: {target_app}")
            subprocess.Popen(target_app)
            time.sleep(2.0)

        messages = [
            {
                "role": "system",
                "content": (
                    "You are Computer Use 2.0. You control a Windows computer. "
                    "You are provided with a UIA (UIAutomation) DOM representing the exact interactive elements on the screen. "
                    "ALWAYS prefer using 'uia_invoke' with the exact 'id' from the DOM instead of clicking blind coordinates. "
                    "This is instantly executed and 100% reliable. "
                    "Only use 'click_coordinates' if the element you need to interact with does not have an ID or does not appear in the DOM."
                )
            },
            {
                "role": "user",
                "content": f"Task: {task_description}"
            }
        ]

        tools = [
            {
                "type": "function",
                "function": {
                    "name": "uia_invoke",
                    "description": "Natively invokes or clicks a UI element using its exact ID from the UIA DOM. This is ultra-fast and reliable.",
                    "parameters": {
                        "type": "object",
                        "properties": {
                            "id": {
                                "type": "string",
                                "description": "The exact ID of the element from the DOM (e.g. '04030201')"
                            }
                        },
                        "required": ["id"]
                    }
                }
            },
            {
                "type": "function",
                "function": {
                    "name": "type_text",
                    "description": "Types text securely. Ensure a text field is focused first via uia_invoke or click.",
                    "parameters": {
                        "type": "object",
                        "properties": {
                            "text": {
                                "type": "string",
                                "description": "The text to type"
                            }
                        },
                        "required": ["text"]
                    }
                }
            },
            {
                "type": "function",
                "function": {
                    "name": "click_coordinates",
                    "description": "Moves the mouse and clicks at exact x,y coordinates on the screen. Use as a fallback.",
                    "parameters": {
                        "type": "object",
                        "properties": {
                            "x": {"type": "integer"},
                            "y": {"type": "integer"}
                        },
                        "required": ["x", "y"]
                    }
                }
            },
            {
                "type": "function",
                "function": {
                    "name": "task_completed",
                    "description": "Call this when the goal has been successfully achieved.",
                    "parameters": {
                        "type": "object",
                        "properties": {
                            "summary": {"type": "string"}
                        },
                        "required": ["summary"]
                    }
                }
            }
        ]

        max_turns = 15
        for turn in range(max_turns):
            print(f"\n--- Turn {turn+1} ---")
            # Perceive state
            print("Perceiving desktop state via UIA...")
            state = bridge.invoke("desktop.perceive", {})
            elements = state.get("interactive_elements", [])
            dom_text = build_uia_dom(elements)
            
            # Read screenshot if needed (we'll provide UIA first to save tokens)
            screen_info = state.get("screen", {})
            screenshot_path = state.get("path") or screen_info.get("path")
            
            observation = f"CURRENT UIA DOM:\n{dom_text}\n"

            # Create message for LLM
            content_payload = [{"type": "text", "text": observation}]
            
            # Attach vision only if UIA tree is extremely small (fallback) or on first turn for context
            if len(elements) < 5 and screenshot_path and os.path.exists(screenshot_path):
                print("UIA Tree looks sparse, attaching visual fallback...")
                b64_img = encode_image_base64(screenshot_path)
                content_payload.append({
                    "type": "image_url",
                    "image_url": {
                        "url": f"data:image/png;base64,{b64_img}",
                        "detail": "high"
                    }
                })

            messages.append({
                "role": "user",
                "content": content_payload
            })

            print("Waiting for OpenAI response...")
            response = client.chat.completions.create(
                model="gpt-4o",  # Using gpt-4o as standard for vision+tools
                messages=messages,
                tools=tools,
                tool_choice="auto",
                max_tokens=1024
            )

            msg = response.choices[0].message
            messages.append(msg)

            if not msg.tool_calls:
                print(f"Assistant: {msg.content}")
                if "done" in (msg.content or "").lower() or "completed" in (msg.content or "").lower():
                    break
                # If it didn't call a tool, prompt it to continue
                continue

            # Process tool calls
            for tool_call in msg.tool_calls:
                name = tool_call.function.name
                args = json.loads(tool_call.function.arguments)
                print(f"Executing LLM Tool Call: {name}({args})")

                result_text = ""
                try:
                    if name == "uia_invoke":
                        res = bridge.invoke("uia.click", {"id": args["id"]})
                        result_text = f"Successfully invoked UIA element {args['id']}"
                    elif name == "type_text":
                        res = bridge.invoke("computer.type", {"text": args["text"]})
                        result_text = f"Typed text: {args['text']}"
                    elif name == "click_coordinates":
                        res = bridge.invoke("computer.click", {"x": args["x"], "y": args["y"]})
                        result_text = f"Clicked at {args['x']}, {args['y']}"
                    elif name == "task_completed":
                        print(f"Task Completed! Summary: {args['summary']}")
                        return
                    else:
                        result_text = f"Unknown tool: {name}"
                except Exception as e:
                    result_text = f"Error executing tool: {e}"

                print(f"Tool Result: {result_text}")
                messages.append({
                    "role": "tool",
                    "tool_call_id": tool_call.id,
                    "content": result_text
                })
            
            # Short wait for UI to update
            time.sleep(1.0)
            
    finally:
        bridge.close()

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--exe", default="bin/Debug/net8.0-windows/WindowsComputerBridge.exe", help="Path to WindowsComputerBridge.exe")
    parser.add_argument("--target", help="App to spawn (e.g. notepad.exe)")
    parser.add_argument("--task", required=True, help="Task for the agent")
    args = parser.parse_args()
    
    run_agent(args.exe, args.target, args.task)
