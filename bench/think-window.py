import contextlib,sys,io
from computer_use import Computer

with Computer(allow_global_input=False) as computer:
    app=computer.app(window_title=sys.argv[1])
    print("ready",flush=True)
    for _ in sys.stdin:
        with contextlib.redirect_stdout(io.StringIO()):
            app.element("Count sample", fresh=True).click(observe="none")
        print("ok",flush=True)
