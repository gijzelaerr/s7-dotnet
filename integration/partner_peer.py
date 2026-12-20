"""A python-snap7 active partner for the .NET partner test.

Connects to the .NET passive partner on the port given as the first argument, sends a 2000-byte
BSEND block, expects it back reversed, then sends a USEND frame of two items (the block's first
three bytes and the block's length). Exits 0 when everything matched.

The peer is active because python-snap7's passive partner starts its accept thread before it marks
itself running, so the thread usually exits at once and no connection is ever accepted.
"""

import sys
import time

from snap7.partner import Partner


def receive(partner: Partner) -> bytes:
    deadline = time.monotonic() + 20
    while time.monotonic() < deadline:
        if partner.b_recv() == 0:
            data = partner.get_recv_data()
            assert data is not None
            return data
    raise TimeoutError("no BSEND block")


def main() -> int:
    partner = Partner(active=True)
    partner.port = int(sys.argv[1])
    partner.start_to("127.0.0.1", "127.0.0.1", 0x1002, 0x1000)
    block = bytes((i * 3) & 0xFF for i in range(2000))
    partner.set_send_data(block)
    partner.b_send()
    if receive(partner) != bytes(reversed(block)):
        print("the block did not come back reversed", file=sys.stderr)
        return 1
    partner.set_u_send_data(block[:3], len(block).to_bytes(2, "big"))
    partner.u_send(2)
    time.sleep(0.5)
    partner.stop()
    return 0


if __name__ == "__main__":
    sys.exit(main())
