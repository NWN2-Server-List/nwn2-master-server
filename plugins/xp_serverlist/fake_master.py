"""A stand-in master on 127.0.0.1:6121 for testing xp_serverlist on the local test server only.

Answers each BMST as nwn2-master-server does (BMSR 0x40 0 0 0, then a BMRQ with an 8-byte token), then asks the game port
the BMST named for its server info (BNXI and a WORD reply port, 0) from another socket, as the master does before it lists
a server, and logs whether a BNXR came back. Stops by itself after --seconds.
"""
import argparse
import socket
import struct
import time


def log(f, text):
    line = time.strftime("%H:%M:%S ") + text
    print(line, flush=True)
    f.write(line + "\n")
    f.flush()


def query_server(host, port):
    q = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    q.settimeout(2.0)
    try:
        q.sendto(b"BNXI\x00\x00", (host, port))   # what nwn2server answers; GOAT pings the same way
        data, src = q.recvfrom(2048)
        return "%s from %s:%d, %d bytes" % (data[:4].decode("latin-1"), src[0], src[1], len(data))
    except OSError as e:
        return "no answer (%s)" % e
    finally:
        q.close()


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--log", required=True)
    ap.add_argument("--seconds", type=int, default=600)
    a = ap.parse_args()
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.bind(("127.0.0.1", 6121))
    s.settimeout(1.0)
    end = time.time() + a.seconds
    with open(a.log, "a", encoding="ascii") as f:
        log(f, "listening on 127.0.0.1:6121 for %d s" % a.seconds)
        while time.time() < end:
            try:
                data, src = s.recvfrom(2048)
            except socket.timeout:
                continue
            except OSError as e:
                log(f, "recv error %s" % e)
                continue
            tag = data[:4].decode("latin-1")
            if tag != "BMST" or len(data) < 6:
                log(f, "%s:%d sent %r (%d bytes), not a check-in" % (src[0], src[1], tag, len(data)))
                continue
            port = struct.unpack_from("<H", data, 4)[0]
            log(f, "BMST from %s:%d, %d bytes, game port %d" % (src[0], src[1], len(data), port))
            s.sendto(b"BMSR\x40\x00\x00\x00", src)
            s.sendto(b"BMRQ" + bytes(range(8)), src)
            log(f, "  server info from %s:%d: %s" % (src[0], port, query_server(src[0], port)))
        log(f, "done")


if __name__ == "__main__":
    main()
