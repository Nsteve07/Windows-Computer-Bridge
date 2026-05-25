import argparse
import json
import os
import subprocess
import threading
import time
import sys
from pathlib import Path
from google import genai
from google.genai import types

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

# --- Gemini Tool Definitions ---

def uia_invoke(id: str) -> str:
    """Natively invokes or clicks a UI element using its exact ID from the UIA DOM."""
    pass

def type_text(text: str) -> str:
    """Types text securely. Ensure a text field is focused first via uia_invoke or click."""
    pass

def click_coordinates(x: int, y: int) -> str:
    """Moves the mouse and clicks at exact x,y coordinates on the screen. Use as a fallback."""
    pass

def window_focus(process_name: str) -> str:
    """Brings a window to the foreground by its process name (e.g. 'notepad'). Use this to recover focus if the human interrupted you."""
    pass

def window_maximize(hwnd: str) -> str:
    """Maximizes a window by its hwnd (handle). Use this if the human minimized your target."""
    pass

def task_completed(summary: str) -> str:
    """Call this when the goal has been successfully achieved."""
    pass


def parse_human_interruption(bridge_result):
    """
    Checks the raw JSON response from the bridge.
    If the status indicates a human interrupted the synthetic input (moved mouse, typed),
    returns a clear prompt for the LLM to recover.
    """
    if isinstance(bridge_result, dict):
        status = bridge_result.get("status", "")
        if status == "interrupted_by_human_input":
            return (
                "🚨 HUMAN_INTERRUPTION_DETECTED: El usuario humano movió físicamente el ratón o "
                "teclado justo cuando ibas a actuar. Tu acción fue ABORTADA por seguridad. "
                "La ventana pudo haber perdido el foco o haber sido movida. "
                "Evalúa el DOM actual. Usa tus herramientas (ej. window_focus, window_maximize) "
                "para recuperar el control de la aplicación antes de intentar interactuar de nuevo."
            )
    return None

def run_agent(exe_path, target_app, task_description, api_key):
    print("Inicializando cliente Gemini...")
    client = genai.Client(api_key=api_key)
    bridge = BridgeClient(exe_path)
    
    gemini_tools = [uia_invoke, type_text, click_coordinates, window_focus, window_maximize, task_completed]
    
    system_instruction = (
        "You are Computer Use 2.0. You control a Windows computer. "
        "You are provided with a UIA (UIAutomation) DOM representing the exact interactive elements on the screen. "
        "ALWAYS prefer using 'uia_invoke' with the exact 'id' from the DOM instead of clicking blind coordinates. "
        "If you receive a HUMAN_INTERRUPTION_DETECTED alert, DO NOT panic. Understand that the user altered the workspace. "
        "If you lost your target window, use 'window_focus' or 'window_maximize' to bring it back, then continue your task."
    )

    try:
        if target_app:
            print(f"Spawning target: {target_app}")
            subprocess.Popen(target_app)
            time.sleep(2.0)

        chat = client.chats.create(
            model="gemini-2.5-flash",
            config=types.GenerateContentConfig(
                system_instruction=system_instruction,
                temperature=0.0,
                tools=gemini_tools,
            )
        )

        prompt = f"Task: {task_description}"
        print(f"Iniciando tarea: {prompt}")

        max_turns = 15
        for turn in range(max_turns):
            print(f"\n--- Turno {turn+1} ---")
            print("Percibiendo estado del escritorio vía UIA (Bridge)...")
            state = bridge.invoke("desktop.perceive", {})
            elements = state.get("interactive_elements", [])
            dom_text = build_uia_dom(elements)
            
            observation_text = f"{prompt}\n\nCURRENT UIA DOM:\n{dom_text}\n"
            
            print("Esperando decisión de Gemini...")
            response = chat.send_message(observation_text)
            
            if response.function_calls:
                for fc in response.function_calls:
                    name = fc.name
                    args = fc.args
                    print(f"Gemini invocó la herramienta: {name}({args})")

                    result_text = ""
                    try:
                        if name == "uia_invoke":
                            res = bridge.invoke("uia.click", {"id": args.get("id")})
                            result_text = parse_human_interruption(res) or f"Successfully invoked UIA element {args.get('id')}"
                        
                        elif name == "type_text":
                            res = bridge.invoke("computer.type", {"text": args.get("text"), "detectHumanInput": True})
                            result_text = parse_human_interruption(res) or f"Typed text: {args.get('text')}"
                        
                        elif name == "click_coordinates":
                            res = bridge.invoke("computer.click", {"x": int(args.get("x")), "y": int(args.get("y"))})
                            result_text = parse_human_interruption(res) or f"Clicked at {args.get('x')}, {args.get('y')}"
                        
                        elif name == "window_focus":
                            res = bridge.invoke("focus_window", {"processName": args.get("process_name")})
                            result_text = f"Attempted to focus {args.get('process_name')}. Status: {res.get('status', 'unknown')}"
                            
                        elif name == "window_maximize":
                            res = bridge.invoke("window.maximize", {"hwnd": args.get("hwnd")})
                            result_text = f"Attempted to maximize hwnd {args.get('hwnd')}."
                        
                        elif name == "task_completed":
                            print(f"¡Tarea Completada! Resumen: {args.get('summary')}")
                            return
                        else:
                            result_text = f"Unknown tool: {name}"
                    except Exception as e:
                        result_text = f"Error executing tool: {e}"
                    
                    print(f"Resultado local: {result_text}")
                    prompt = f"Tool result for {name}: {result_text}. Now determine the next step based on the new DOM."
            else:
                print(f"Gemini (sin tool_call): {response.text}")
                if "completado" in (response.text or "").lower() or "done" in (response.text or "").lower():
                    break
                prompt = "Please use a tool to interact with the computer."
            
            time.sleep(1.0)
            
    finally:
        bridge.close()

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--exe", default="src/WindowsComputerBridge/bin/Debug/net10.0-windows10.0.26100.0/WindowsComputerBridge.exe", help="Path to WindowsComputerBridge.exe")
    parser.add_argument("--target", help="App to spawn (e.g. notepad.exe)")
    parser.add_argument("--task", required=True, help="Task for the agent")
    parser.add_argument("--apikey", required=True, help="Gemini API Key")
    args = parser.parse_args()
    
    run_agent(args.exe, args.target, args.task, args.apikey)
