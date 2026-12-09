"""Writes the signed bytes and the signature container (CMS, DER) of the last signature of a PDF, so that a validator
independent of miPDFlib can check them:

    python3 signature-parts.py signed.pdf content.bin signature.der
    openssl cms -verify -binary -inform DER -in signature.der -content content.bin -CAfile signer.pem -purpose any

Expects the signature to cover the whole file (the last revision), as the signed documents of MiPdf.Conformance do.
"""
import re
import sys


def der_length(data):
    """Length of the DER object at the start of data (tag, length octets and content)."""
    if data[1] < 0x80:
        return 2 + data[1]
    count = data[1] & 0x7F
    return 2 + count + int.from_bytes(data[2:2 + count], "big")


def main(pdf_path, content_path, container_path):
    with open(pdf_path, "rb") as f:
        pdf = f.read()
    ranges = re.findall(rb"/ByteRange\s*\[\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*\]", pdf)
    if not ranges:
        sys.exit(f"{pdf_path}: no /ByteRange")
    start1, length1, start2, length2 = map(int, ranges[-1])
    if start1 != 0 or pdf[length1:length1 + 1] != b"<" or pdf[start2 - 1:start2] != b">" or start2 + length2 != len(pdf):
        sys.exit(f"{pdf_path}: the byte range does not cover the whole file except the signature container")
    with open(content_path, "wb") as f:
        f.write(pdf[:length1] + pdf[start2:])
    container = bytes.fromhex(pdf[length1 + 1:start2 - 1].decode("ascii"))
    with open(container_path, "wb") as f:
        f.write(container[:der_length(container)])  # without the zeros that pad the reserved space


if __name__ == "__main__":
    if len(sys.argv) != 4:
        sys.exit(__doc__)
    main(*sys.argv[1:])
