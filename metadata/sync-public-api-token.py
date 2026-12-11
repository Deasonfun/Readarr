#!/usr/bin/env python3
"""Retain the pinned working provider's public AppSync compatibility token.

This is an upstream application's embedded public client token, not a user's
API key or password. Never print it. The source revision under test contains
an older token which returns HTTP401 for uncached searches.
"""
import pathlib
import re
import sys


def synchronize(binary, source):
    pattern = r'(defaultToken, err := hex.DecodeString\(")([0-9a-f]+)("\))'
    match = re.search(pattern, source)
    if match is None:
        raise ValueError('Expected upstream token declaration not found')
    previous = match.group(2)
    if not bytes.fromhex(previous).startswith(b'da2-'):
        raise ValueError('Unexpected public token format')
    width = len(previous) - len('6461322d')
    candidates = set(re.findall(rb'6461322d[0-9a-f]{' + str(width).encode() + rb'}', binary))
    if len(candidates) != 1:
        raise ValueError('Expected exactly one embedded public token in pinned provider')
    current = candidates.pop().decode('ascii')
    decoded = bytes.fromhex(current)
    if not decoded.startswith(b'da2-') or not decoded[4:].isalnum():
        raise ValueError('Invalid embedded public token format')
    return source[:match.start(2)] + current + source[match.end(2):]


if __name__ == '__main__':
    if len(sys.argv) != 3:
        raise SystemExit('Usage: sync-public-api-token.py PINNED_BINARY UPSTREAM_GR_GO')
    binary = pathlib.Path(sys.argv[1]).read_bytes()
    source_path = pathlib.Path(sys.argv[2])
    source_path.write_text(synchronize(binary, source_path.read_text()))
    print('Pinned provider public API compatibility preserved; token not logged.')
