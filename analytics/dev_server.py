"""Run the development API until the MVC launcher closes its stdin pipe."""

import os
from pathlib import Path
import sys
from threading import Thread

import uvicorn


class DevelopmentServer(uvicorn.Server):
    async def startup(self, sockets=None):
        await super().startup(sockets=sockets)
        if self.started:
            Thread(target=self.stop_on_parent_exit, daemon=True).start()

    def stop_on_parent_exit(self):
        os.read(0, 1)
        self.should_exit = True


def main():
    host, port = sys.argv[1:]
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    server = DevelopmentServer(uvicorn.Config("app.main:app", host=host, port=int(port)))
    server.run()


if __name__ == "__main__":
    main()
