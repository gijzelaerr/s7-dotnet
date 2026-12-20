"""Drive python-snap7's client against this library's server (tools/S7.ServerHost).

Builds and starts the server, then runs python-snap7's client operations against it and checks the answers.
python-snap7 must be importable (CI installs the commit in SNAP7_PIN).
"""

import datetime
import pathlib
import subprocess
import sys

import snap7
from snap7.type import Area, Block

ROOT = pathlib.Path(__file__).resolve().parent.parent


def check(client: snap7.Client) -> None:
    assert client.get_pdu_length() == 480
    assert client.db_read(1, 10, 6) == bytearray(range(10, 16))
    client.db_write(3, 4, bytearray(b"\x01\x02\x03"))
    assert client.db_read(3, 3, 5) == bytearray(b"\x00\x01\x02\x03\x00")
    data = bytearray((i * 7) & 0xFF for i in range(5000))
    client.db_write(2, 1000, data)
    assert client.db_read(2, 1000, len(data)) == data
    client.mb_write(4, 3, bytearray(b"\x09\x08\x07"))
    assert client.mb_read(4, 3) == bytearray(b"\x09\x08\x07")
    client.ct_write(4, 1, bytearray(b"\x12\x34"))
    assert client.ct_read(4, 1) == bytearray(b"\x12\x34")
    items = [{"area": Area.DB, "db_number": 1, "start": i * 9, "size": 2} for i in range(45)]
    _, values = client.read_multi_vars(items)
    assert [bytes(v) for v in values] == [bytes([(i * 9) & 0xFF, (i * 9 + 1) & 0xFF]) for i in range(45)]
    assert client.get_cpu_state() == "S7CpuStatusRun"
    client.plc_stop()
    assert client.get_cpu_state() == "S7CpuStatusStop"
    client.plc_hot_start()
    assert client.get_cpu_info().ModuleTypeName == b"CPU 315-2 PN/DP"
    assert client.get_order_code().OrderCode == b"6ES7 315-2EH14-0AB0"
    assert len(client.read_szl_list()) > 0
    client.get_plc_datetime()
    client.set_plc_datetime(datetime.datetime(2024, 2, 29, 13, 14, 15))
    assert client.list_blocks().DBCount == 3
    assert 1 in list(client.list_blocks_of_type(Block.DB, 10))
    assert client.get_block_info(Block.DB, 1).MC7Size == 1024
    assert bytes(client.upload(1)) == bytes(range(256)) * 4
    client.download(bytearray(range(100)), 3)
    assert client.db_read(3, 0, 100) == bytearray(range(100))
    client.set_session_password("secret")
    client.clear_session_password()


def main() -> int:
    subprocess.check_call(["dotnet", "build", str(ROOT / "tools" / "S7.ServerHost"), "-c", "Release"], cwd=ROOT)
    server = subprocess.Popen(
        ["dotnet", "run", "--no-build", "-c", "Release", "--project", str(ROOT / "tools" / "S7.ServerHost")],
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        text=True,
        cwd=ROOT,
    )
    try:
        assert server.stdout is not None
        line = server.stdout.readline().split()
        if len(line) != 2 or line[0] != "PORT":
            print("the server did not start", file=sys.stderr)
            return 1
        client = snap7.Client()
        client.connect("127.0.0.1", 0, 1, int(line[1]))
        try:
            check(client)
        finally:
            client.disconnect()
        print("python-snap7's client passes against the .NET server")
        return 0
    finally:
        if server.stdin is not None:
            server.stdin.close()
        server.wait(timeout=30)


if __name__ == "__main__":
    sys.exit(main())
