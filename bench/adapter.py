"""One resident adapter, one JSON record per line. No desktop or credentials."""
import asyncio
import json
import sys
from time import perf_counter

sys.stdin.reconfigure(encoding="utf-8")
sys.stdout.reconfigure(encoding="utf-8")
name, endpoint, token = sys.argv[1:4]
if name == "Freefall":
    from freefall.providers.deepseek import DeepSeekProvider, Message
    provider = DeepSeekProvider("deepseek-flash", token, endpoint)
else:
    sys.path.insert(0, sys.argv[4])
    from openskydive_bridge.live_asr_chat import Server, Reply
    server = Server(endpoint+"/chat/completions", token, "deepseek-flash", False, True)

async def turn(messages):
    start = perf_counter()
    first = None
    text = ""
    if name == "Freefall":
        async for delta in provider.stream([Message(**m) for m in messages], max_tokens=96):
            if first is None:
                first = perf_counter()
            text += delta
    else:
        # The live ASR chat transport consumes a whole JSON reply. Omit voice and its prompts.
        async with server.client(None, 20) as client:
            r = await client.post(server.url, json=dict(model=server.model, messages=messages,
                temperature=0.2, max_tokens=96, thinking={"type":"disabled"}))
            r.raise_for_status()
            text = Reply.of(r.json(), server).said
            first = perf_counter()
    return dict(text=text, first=round(((first or perf_counter())-start)*1000))

async def main():
    print('{"ready":true}', flush=True)
    for line in sys.stdin:
        try:
            result = await turn(json.loads(line))
        except Exception as exc:
            result = {"error":type(exc).__name__}
        print(json.dumps(result), flush=True)

asyncio.run(main())
