"""The regression corpus of miPDFlib: PDF files written here byte by byte, without miPDFlib, and the results expected
of them, taken from what this script puts into the files and confirmed by tools independent of miPDFlib.

    python tests/MiPdf.Tests/Corpus/corpus.py --gs "C:/Program Files/gs/gs10.07.1/bin/gswin64c.exe" --pdftotext pdftotext

For every case it writes <category>/<name>.pdf, unless the file is there already (--rewrite writes it again), and
<category>/<name>.json with what is expected of it:

- what the script put into the file: the page sizes and rotations, outlines, links, form fields, passwords;
- the text of every page, as the script wrote it - Ghostscript (txtwrite) and pdftotext must read the same text,
  or the case says why they cannot (for example ActualText, which neither of them reads);
- for pages without fonts that depend on the installed fonts, an 8 x 8 grid of the mean gray of the page rendered
  by Ghostscript at 36 dpi, which the rendering of miPDFlib must match within a tolerance.

The files are kept in the repository; the JSON files are written again on every run, so that a change of a reference
shows in the diff. The files are synthetic and free of third-party content: the only fonts embedded are made here
(boxes as glyphs), and the files of Ghostscript are made from PostScript programs written here.

Requires Python 3.10+, the packages cryptography (AES) and Pillow (JPEG), Ghostscript and pdftotext (xpdf or poppler).
"""

import argparse
import hashlib
import io
import json
import locale
import os
import re
import struct
import subprocess
import sys
import tempfile
import unicodedata
import zlib

HERE = os.path.dirname(os.path.abspath(__file__))
GRID = 8
DPI = 36  # the resolution of the grid: miPDFlib renders the pages at it
SUPERSAMPLING = 8  # Ghostscript renders them at 8 x 36 dpi, as it widens small fills and samples images at low resolutions


# ---------------------------------------------------------------------------------------------------------- objects

class Name(str):
    """A PDF name."""


class Ref:
    def __init__(self, number, generation=0):
        self.number, self.generation = number, generation


class Raw(bytes):
    """Bytes written as they are (operators, a ready-made object)."""


class Stream:
    def __init__(self, entries, data, compress=True):
        self.entries, self.data, self.compress = dict(entries), data, compress


def text_bytes(text):
    """A text string: PDFDocEncoding for Latin-1 without the C1 range, else UTF-16BE with its byte order mark."""
    if all(ord(c) < 0x80 or (0xA1 <= ord(c) <= 0xFF and ord(c) != 0xAD) for c in text):
        return text.encode('latin-1')
    return b'\xfe\xff' + text.encode('utf-16-be')


def number(value):
    if isinstance(value, bool):
        return b'true' if value else b'false'
    if isinstance(value, int):
        return str(value).encode()
    s = ('%.5f' % value).rstrip('0').rstrip('.')
    return (s if s not in ('', '-0') else '0').encode()


def literal(data):
    out = bytearray(b'(')
    for b in data:
        if b in b'()\\':
            out += b'\\' + bytes([b])
        elif b == 0x0D:
            out += b'\\r'
        elif b == 0x0A:
            out += b'\\n'
        else:
            out.append(b)
    return bytes(out + b')')


def name(value):
    out = bytearray(b'/')
    for b in value.encode('utf-8'):
        out += b'#%02X' % b if b < 0x21 or b > 0x7E or b in b'#()<>[]{}/%' else bytes([b])
    return bytes(out)


def serialize(obj, encrypt=None):
    """Writes an object; encrypt(data) encrypts its strings (the key of the object is in the function)."""
    if obj is None:
        return b'null'
    if isinstance(obj, Raw):
        return bytes(obj)
    if isinstance(obj, Name):
        return name(obj)
    if isinstance(obj, (bool, int, float)):
        return number(obj)
    if isinstance(obj, Ref):
        return b'%d %d R' % (obj.number, obj.generation)
    if isinstance(obj, (str, bytes)):
        data = text_bytes(obj) if isinstance(obj, str) else obj
        if encrypt:
            data = encrypt(data)
        return b'<' + data.hex().upper().encode() + b'>' if encrypt or isinstance(obj, bytes) else literal(data)
    if isinstance(obj, list):
        return b'[' + b' '.join(serialize(o, encrypt) for o in obj) + b']'
    if isinstance(obj, dict):
        return b'<<' + b''.join(b' ' + name(k) + b' ' + serialize(v, encrypt) for k, v in obj.items()) + b' >>'
    raise TypeError(type(obj))


class Pdf:
    """Objects numbered from 1 (or first, all with one generation) and written with a cross-reference table or
    stream."""

    def __init__(self, version='1.7', first=1, generation=0):
        self.version = version
        self.objects = {}
        self.encryption = None
        self.first, self.generation = first, generation

    def add(self, obj=None):
        n = self.first + len(self.objects)
        self.objects[n] = obj
        return Ref(n, self.generation)

    def set(self, ref, obj):
        self.objects[ref.number] = obj

    def body(self, n, obj):
        own_filter = isinstance(obj, CryptFilterStream)
        enc = (self.encryption.for_object(n, self.generation, own_filter)
               if self.encryption and not getattr(obj, 'unencrypted', False) else None)
        # with /EFF only: the data of embedded files is encrypted, nothing else (/StmF and /StrF /Identity)
        only_files = self.encryption is not None and self.encryption.embedded_files_only
        if isinstance(obj, Stream):
            data = zlib.compress(obj.data, 9) if obj.compress else obj.data
            entries = dict(obj.entries)
            if own_filter:
                # its crypt filter comes first: /Crypt with the name of a crypt filter of /CF in its decode parameters
                entries.update(Filter=[Name('Crypt'), Name('FlateDecode')], DecodeParms=[{'Name': Name('StdCF')}, None])
            elif obj.compress:
                entries['Filter'] = Name('FlateDecode') if 'Filter' not in entries else [Name('FlateDecode'), entries['Filter']]
            if enc and (not only_files or isinstance(obj, EmbeddedFileStream)):
                data = enc(data)
            entries['Length'] = len(data)
            return serialize(entries, None if only_files else enc) + b'\nstream\n' + data + b'\nendstream'
        return serialize(obj, None if only_files else enc)

    def write(self, trailer, xref='table', object_stream=(), header=None):
        """The file; xref is 'table' or 'stream'; the objects in object_stream are written into an object stream."""
        out = bytearray(header or b'%PDF-' + self.version.encode() + b'\n%\xe2\xe3\xcf\xd3\n')
        offsets = {}
        compressed = {}
        for n, obj in sorted(self.objects.items()):
            if n in object_stream:
                continue
            offsets[n] = len(out)
            out += b'%d %d obj\n' % (n, self.generation) + self.body(n, obj) + b'\nendobj\n'
        if self.first > 1:
            # a subsection for the free object 0 and one for the objects
            assert xref == 'table' and not object_stream
            start = len(out)
            out += b'xref\n0 1\n0000000000 65535 f \n%d %d\n' % (self.first, len(offsets))
            for n in range(self.first, self.first + len(offsets)):
                out += b'%010d %05d n \n' % (offsets[n], self.generation)
            out += b'trailer\n' + serialize(dict(trailer, Size=max(offsets) + 1)) + b'\nstartxref\n%d\n%%%%EOF\n' % start
            return bytes(out)
        if object_stream:
            parts, index = [], []
            for i, n in enumerate(object_stream):
                data = serialize(self.objects[n])
                index.append(b'%d %d' % (n, sum(len(p) + 1 for p in parts)))
                parts.append(data)
                compressed[n] = i
            head = b' '.join(index) + b'\n'
            stream_number = max(self.objects) + 1
            offsets[stream_number] = len(out)
            data = head + b'\n'.join(parts) + b'\n'
            out += b'%d 0 obj\n' % stream_number + self.body(stream_number, Stream(
                {'Type': Name('ObjStm'), 'N': len(object_stream), 'First': len(head)}, data)) + b'\nendobj\n'
        size = max(list(offsets) + list(compressed)) + 1
        if xref == 'table':
            start = len(out)
            out += b'xref\n0 %d\n0000000000 65535 f \n' % size
            for n in range(1, size):
                out += b'%010d 00000 n \n' % offsets[n] if n in offsets else b'0000000000 65535 f \n'
            out += b'trailer\n' + serialize(dict(trailer, Size=size)) + b'\nstartxref\n%d\n%%%%EOF\n' % start
            return bytes(out)
        stream_number = size
        size += 1
        start = len(out)
        rows = [b'\x00\x00\x00\x00\xff\xff']
        for n in range(1, stream_number):
            if n in compressed:
                rows.append(struct.pack('>BIB', 2, max(self.objects) + 1, compressed[n]))
            else:
                rows.append(struct.pack('>BIB', 1, offsets[n], 0))
        rows.append(struct.pack('>BIB', 1, start, 0))
        entries = dict(trailer, Type=Name('XRef'), Size=size, W=[1, 4, 1])
        data = zlib.compress(b''.join(rows), 9)
        entries.update({'Filter': Name('FlateDecode'), 'Length': len(data)})
        out += b'%d 0 obj\n' % stream_number + serialize(entries) + b'\nstream\n' + data + b'\nendstream\nendobj\n'
        out += b'startxref\n%d\n%%%%EOF\n' % start
        return bytes(out)


# ------------------------------------------------------------------------------------------------------ encryption

PAD = bytes.fromhex('28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A')


def rc4(key, data):
    s = list(range(256))
    j = 0
    for i in range(256):
        j = (j + s[i] + key[i % len(key)]) % 256
        s[i], s[j] = s[j], s[i]
    out, i, j = bytearray(), 0, 0
    for b in data:
        i = (i + 1) % 256
        j = (j + s[i]) % 256
        s[i], s[j] = s[j], s[i]
        out.append(b ^ s[(s[i] + s[j]) % 256])
    return bytes(out)


def aes_cbc(key, iv, data, pad=True):
    from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes
    if pad:
        n = 16 - len(data) % 16
        data += bytes([n]) * n
    encryptor = Cipher(algorithms.AES(key), modes.CBC(iv)).encryptor()
    return encryptor.update(data) + encryptor.finalize()


def aes_ecb(key, data):
    from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes
    encryptor = Cipher(algorithms.AES(key), modes.ECB()).encryptor()
    return encryptor.update(data) + encryptor.finalize()


class Encryption:
    """The standard security handler: R2 and R3 (RC4), R4 (AES-128 or RC4 in a crypt filter), R5 (AES-256 of the Adobe
    extension to PDF 1.7) and R6 (AES-256), written as ISO 32000-2, 7.6.4 describes it; the IVs are made from the object
    numbers, so that the files are the same on every run. length is the key length in bytes of R3 and R4 (RC4), cfm
    the method of the crypt filter of R4 (AESV2 or V2); length_entry False leaves out /Length of R3, whose default is
    40 bits; embedded_files_only encrypts only embedded files (R4 to R6): /StmF and /StrF /Identity, /EFF /StdCF, which
    asks for the password when an embedded file is opened (/AuthEvent /EFOpen)."""

    def __init__(self, revision, user, owner, file_id, permissions=-3904, length=16, cfm='AESV2', encrypt_metadata=True,
                 length_entry=True, embedded_files_only=False):
        self.revision, self.p, self.id = revision, permissions, file_id
        self.cfm, self.encrypt_metadata, self.length_entry = cfm, encrypt_metadata, length_entry
        self.embedded_files_only = embedded_files_only
        self.counter = 0
        if revision >= 5:
            # revision 5: one SHA-256 of password, salt and /U; revision 6: Algorithm 2.B
            hash_ = self.hash6 if revision == 6 else lambda password, salt, udata: hashlib.sha256(password + salt + udata).digest()
            self.key = hashlib.sha256(b'file key' + file_id).digest()
            u_salt, uk_salt, o_salt, ok_salt = (hashlib.md5(s + file_id).digest()[:8] for s in (b'u', b'uk', b'o', b'ok'))
            user_b, owner_b = user.encode('utf-8')[:127], owner.encode('utf-8')[:127]
            self.u = hash_(user_b, u_salt, b'') + u_salt + uk_salt
            self.ue = aes_cbc(hash_(user_b, uk_salt, b''), bytes(16), self.key, pad=False)
            self.o = hash_(owner_b, o_salt, self.u) + o_salt + ok_salt
            self.oe = aes_cbc(hash_(owner_b, ok_salt, self.u), bytes(16), self.key, pad=False)
            self.perms = aes_ecb(self.key, struct.pack('<i', permissions) + b'\xff\xff\xff\xff' + (b'T' if encrypt_metadata else b'F')
                                 + b'adb' + hashlib.md5(file_id).digest()[:4])
            return
        n = 5 if revision == 2 else length
        owner_key = hashlib.md5((owner.encode('latin-1') + PAD)[:32]).digest()
        if revision >= 3:
            # the first n bytes of the hash, as in Algorithm 2 (h): the text of Algorithm 3 (c) does not say so, but
            # readers (xpdf, Ghostscript, MuPDF) take only these
            for _ in range(50):
                owner_key = hashlib.md5(owner_key[:n]).digest()
        o = rc4(owner_key[:n], (user.encode('latin-1') + PAD)[:32])
        if revision >= 3:
            for i in range(1, 20):
                o = rc4(bytes(b ^ i for b in owner_key[:n]), o)
        self.o = o
        key = hashlib.md5((user.encode('latin-1') + PAD)[:32] + o + struct.pack('<i', permissions) + file_id
                          + (b'\xff\xff\xff\xff' if revision >= 4 and not encrypt_metadata else b'')).digest()
        if revision >= 3:
            for _ in range(50):
                key = hashlib.md5(key[:n]).digest()
        self.key = key[:n]
        if revision == 2:
            self.u = rc4(self.key, PAD)
        else:
            u = rc4(self.key, hashlib.md5(PAD + file_id).digest())
            for i in range(1, 20):
                u = rc4(bytes(b ^ i for b in self.key), u)
            self.u = u + bytes(16)

    @staticmethod
    def hash6(password, salt, udata):
        k = hashlib.sha256(password + salt + udata).digest()
        i = 0
        while True:
            k1 = (password + k + udata) * 64
            e = aes_cbc(k[:16], k[16:32], k1, pad=False)
            k = (hashlib.sha256, hashlib.sha384, hashlib.sha512)[sum(e[:16]) % 3](e).digest()
            i += 1
            if i >= 64 and e[-1] <= i - 32:
                return k[:32]

    def dictionary(self):
        # /EncryptMetadata has a meaning from V 4 on; /Length only for V 2 and 3, for V 4 the crypt filter has it (in
        # bytes for the standard security handler)
        metadata = {} if self.encrypt_metadata else {'EncryptMetadata': False}
        event = Name('EFOpen' if self.embedded_files_only else 'DocOpen')
        filters = ({'StmF': Name('Identity'), 'StrF': Name('Identity'), 'EFF': Name('StdCF')} if self.embedded_files_only
                   else {'StmF': Name('StdCF'), 'StrF': Name('StdCF')})
        if self.revision >= 5:
            return {'Filter': Name('Standard'), 'V': 5, 'R': self.revision, 'P': self.p, 'O': self.o, 'U': self.u,
                    'OE': self.oe, 'UE': self.ue, 'Perms': self.perms,
                    'CF': {'StdCF': {'CFM': Name('AESV3'), 'AuthEvent': event, 'Length': 32}}, **filters, **metadata}
        if self.revision == 4:
            return {'Filter': Name('Standard'), 'V': 4, 'R': 4, 'P': self.p, 'O': self.o, 'U': self.u,
                    'CF': {'StdCF': {'CFM': Name(self.cfm), 'AuthEvent': event, 'Length': len(self.key)}}, **filters, **metadata}
        length = {'Length': 8 * len(self.key)} if self.length_entry else {}
        return {'Filter': Name('Standard'), 'V': 1 if self.revision == 2 else 2, 'R': self.revision,
                **length, 'P': self.p, 'O': self.o, 'U': self.u}

    def for_object(self, n, g, own_filter=False):
        """The encryption of the strings or the stream of object n, generation g. own_filter: a stream with a crypt
        filter of its own, encrypted with the file key itself, as step b of Algorithm 1 (ISO 32000-2, 7.6.3.1) adds the
        object number only for strings and streams without one; Acrobat writes embedded files so."""
        def encrypt(data):
            self.counter += 1
            iv = hashlib.md5(b'iv %d %d' % (n, self.counter)).digest()
            if self.revision >= 5:
                return iv + aes_cbc(self.key, iv, data)
            aes = self.revision == 4 and self.cfm == 'AESV2'
            salt = b'sAlT' if aes else b''
            key = self.key if own_filter else hashlib.md5(
                self.key + struct.pack('<i', n)[:3] + struct.pack('<i', g)[:2] + salt).digest()[:min(len(self.key) + 5, 16)]
            return iv + aes_cbc(key, iv, data) if aes else rc4(key, data)
        return encrypt


# ------------------------------------------------------------------------------------------------------ the box font

GLYPH_NAMES = {' ': 'space', '.': 'period', ',': 'comma', '-': 'hyphen', ':': 'colon', '!': 'exclam',
               **{str(d): n for d, n in enumerate(['zero', 'one', 'two', 'three', 'four', 'five', 'six', 'seven', 'eight', 'nine'])}}


def box_font(pdf, characters):
    """A Type 3 font whose glyphs are boxes (high for capitals and digits, low for small letters, down for
    descenders), under the standard glyph names of the characters: a font that renders the same everywhere."""
    procs, widths = {}, []
    codes = sorted({ord(c) for c in characters})
    for c in codes:
        ch = chr(c)
        glyph = GLYPH_NAMES.get(ch, ch)
        if ch == ' ':
            procs[glyph] = pdf.add(Stream({}, b'300 0 d0', compress=False))
            continue
        bottom, top = (-200, 500) if ch in 'gjpqy' else (0, 500) if ch.islower() else (0, 700)
        procs[glyph] = pdf.add(Stream({}, b'600 0 0 %d 600 %d d1 60 %d 480 %d re f' % (bottom, top, bottom, top - bottom), compress=False))
    width = {c: 300 if chr(c) == ' ' else 600 for c in codes}
    return pdf.add({
        'Type': Name('Font'), 'Subtype': Name('Type3'), 'FontBBox': [0, -200, 600, 700],
        'FontMatrix': [0.001, 0, 0, 0.001, 0, 0], 'CharProcs': procs,
        'Encoding': {'Type': Name('Encoding'), 'Differences': sum(([c, Name(GLYPH_NAMES.get(chr(c), chr(c)))] for c in codes), [])},
        'FirstChar': codes[0], 'LastChar': codes[-1], 'Widths': [width.get(c, 0) for c in range(codes[0], codes[-1] + 1)],
        'Resources': {}})


def text_op(text, x, y, size=24, font='B'):
    return b'BT /%s %s Tf %s %s Td %s Tj ET\n' % (font.encode(), number(size), number(x), number(y), literal(text.encode('latin-1')))


def single_page(pdf, content, width=300, height=200, resources=None, extra=None):
    """A catalog with one page; returns the references of the catalog and the page (the page tree is the object
    before the page)."""
    contents = pdf.add(Stream({}, content))
    pages = pdf.add()
    page = pdf.add(dict({'Type': Name('Page'), 'Parent': pages, 'MediaBox': [0, 0, width, height],
                         'Resources': resources or {}, 'Contents': contents}, **(extra or {})))
    pdf.set(pages, {'Type': Name('Pages'), 'Kids': [page], 'Count': 1})
    catalog = pdf.add({'Type': Name('Catalog'), 'Pages': pages})
    return catalog, page


def page_facts(*texts, width=300, height=200, rotation=0, grid=True):
    return [{'mediaBox': [0, 0, width, height], 'rotation': rotation, 'text': t, 'grid': grid} for t in texts]


FILE_ID = hashlib.md5(b'miPDFlib corpus').digest()

CASES = []


def case(category, name, description, features):
    def register(make):
        CASES.append((category, name, description, features, make))
        return make
    return register


# ------------------------------------------------------------------------------------------------------- structure

@case('structure', 'xref-table', 'One page with a cross-reference table, text in a Type 3 font and a gray box.',
      ['xref-table', 'type3-font'])
def xref_table():
    pdf = Pdf('1.4')
    font = box_font(pdf, 'Cross-reference table')
    catalog, _ = single_page(pdf, text_op('Cross-reference table', 10, 120, 14) + b'0.5 g 40 20 120 60 re f\n',
                             resources={'Font': {'B': font}})
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {'pages': page_facts('Cross-reference table')}


@case('structure', 'xref-stream', 'One page whose catalog, pages, page and font are in an object stream, found '
      'through a cross-reference stream.', ['xref-stream', 'object-stream', 'type3-font'])
def xref_stream():
    pdf = Pdf('1.5')
    font = box_font(pdf, 'Object streams')
    catalog, page = single_page(pdf, text_op('Object streams', 20, 120) + b'0 0 1 rg 200 20 80 80 re f\n',
                                resources={'Font': {'B': font}})
    in_stream = [font.number, page.number, page.number - 1, catalog.number]
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}, xref='stream', object_stream=in_stream), \
        {'pages': page_facts('Object streams')}


@case('structure', 'hybrid', 'A hybrid file (PDF 1.5): a cross-reference table for the objects outside the object '
      'stream, and /XRefStm for those in it, which readers of PDF 1.4 do not see.', ['xref-table', 'xref-stream', 'hybrid'])
def hybrid():
    return hybrid_file('omitted')


@case('structure', 'hybrid-update-section', 'A hybrid file as in the example of ISO 32000-2, 7.5.8.4: the main '
      'cross-reference table has free entries (generation 65535, linked to object 0) for the objects in the object '
      'stream, and an update section without entries has /XRefStm, where readers find them.',
      ['xref-table', 'xref-stream', 'hybrid', 'incremental-update'])
def hybrid_update_section():
    return hybrid_file('update-section')


@case('structure', 'hybrid-free-entries', 'A hybrid file whose cross-reference table has free entries for the objects '
      'in the object stream, which /XRefStm of the same trailer lists (ISO 32000-2, 7.5.8.4, has the free entries in '
      'a previous section): the objects are taken from the cross-reference stream.', ['xref-table', 'xref-stream', 'hybrid'])
def hybrid_free_entries():
    data, facts = hybrid_file('free-entries')
    return data, dict(facts, unconfirmedBy={'pdftotext': 'takes the free entries of the table, so that the page tree '
                                                         'is null'})


def hybrid_file(layout):
    """A hybrid file with the objects of the object stream left out of the table ('omitted'), as free entries of the
    same section ('free-entries'), or as free entries of the main section before an update section with /XRefStm
    ('update-section')."""
    pdf = Pdf('1.5')
    font = box_font(pdf, 'Hybrid file')
    catalog, page = single_page(pdf, text_op('Hybrid file', 40, 120) + b'1 0 0 rg 20 20 260 40 re f\n',
                                resources={'Font': {'B': font}})
    # the table lists the objects outside the object stream; the stream holds the font, the page tree and the page
    in_stream = [font.number, page.number - 1, page.number]
    base = pdf.write({'Root': catalog}, xref='stream', object_stream=in_stream)
    # split the file written with a cross-reference stream into one with a table and the stream as /XRefStm
    start = int(re.findall(rb'startxref\n(\d+)', base)[-1])
    xref_obj = int(re.match(rb'(\d+) 0 obj', base[start:]).group(1))
    out = bytearray(base[:base.rindex(b'startxref')])
    offsets = {int(m.group(1)): m.start() for m in re.finditer(rb'(?m)^(\d+) 0 obj', bytes(out))}
    table_start = len(out)
    size = xref_obj + 1
    trailer = {'Size': size, 'Root': catalog, 'XRefStm': start, 'ID': [FILE_ID, FILE_ID]}
    if layout != 'omitted':
        # one subsection for all objects; those in the object stream are free for readers without /XRefStm
        out += b'xref\n0 %d\n0000000000 65535 f \n' % size
        for n in range(1, size):
            out += b'0000000000 65535 f \n' if n in in_stream else b'%010d 00000 n \n' % offsets[n]
        if layout == 'update-section':
            out += b'trailer\n' + serialize({'Size': size, 'Root': catalog, 'ID': [FILE_ID, FILE_ID]}) + b'\n'
            trailer = {'Size': size, 'Root': catalog, 'Prev': table_start, 'XRefStm': start, 'ID': [FILE_ID, FILE_ID]}
            table_start = len(out)
            out += b'xref\n0 0\n'
    else:
        # the objects in the object stream are left out of the table: readers find them through /XRefStm
        listed = [n for n in range(1, size) if n not in in_stream]
        out += b'xref\n0 1\n0000000000 65535 f \n'
        run_start = 0
        while run_start < len(listed):
            run_end = run_start
            while run_end + 1 < len(listed) and listed[run_end + 1] == listed[run_end] + 1:
                run_end += 1
            out += b'%d %d\n' % (listed[run_start], run_end - run_start + 1)
            for n in listed[run_start:run_end + 1]:
                out += b'%010d 00000 n \n' % offsets[n]
            run_start = run_end + 1
    out += b'trailer\n' + serialize(trailer) + b'\nstartxref\n%d\n%%%%EOF\n' % table_start
    return bytes(out), {'pages': page_facts('Hybrid file')}


@case('structure', 'incremental-update', 'A page changed by an incremental update: new contents and a title; the '
      'version before the update is the start of the file.', ['xref-table', 'incremental-update', 'type3-font'])
def incremental_update():
    pdf = Pdf('1.4')
    font = box_font(pdf, 'First version Second')
    catalog, page = single_page(pdf, text_op('First version', 20, 120) + b'0.8 g 20 20 100 50 re f\n',
                                resources={'Font': {'B': font}})
    base = pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]})
    out = bytearray(base)
    offsets = {}
    new_contents = len(pdf.objects) + 1
    info = new_contents + 1
    page_obj = pdf.objects[page.number]
    page_obj = dict(page_obj, Contents=Ref(new_contents))
    for n, obj in ((page.number, page_obj),
                   (new_contents, Stream({}, text_op('Second version', 20, 120) + b'0.2 g 180 20 100 50 re f\n')),
                   (info, {'Title': 'Updated title'})):
        offsets[n] = len(out)
        out += b'%d 0 obj\n' % n + pdf.body(n, obj) + b'\nendobj\n'
    start = len(out)
    out += b'xref\n0 1\n0000000000 65535 f \n'
    out += b'%d 1\n%010d 00000 n \n' % (page.number, offsets[page.number])
    out += b'%d 2\n%010d 00000 n \n%010d 00000 n \n' % (new_contents, offsets[new_contents], offsets[info])
    prev = int(re.findall(rb'startxref\n(\d+)', base)[-1])
    out += b'trailer\n' + serialize({'Size': info + 1, 'Root': catalog, 'Info': Ref(info), 'Prev': prev,
                                     'ID': [FILE_ID, FILE_ID]}) + b'\nstartxref\n%d\n%%%%EOF\n' % start
    return bytes(out), {'pages': page_facts('Second version'), 'title': 'Updated title',
                        'versions': [{'length': len(base), 'pages': page_facts('First version')}]}


@case('structure', 'page-tree', 'Four pages in a page tree of three levels that inherit the media box, the '
      'resources and the rotation from their parents, one with a crop box of its own.', ['page-tree', 'inheritance', 'rotation'])
def page_tree():
    pdf = Pdf('1.4')
    font = box_font(pdf, 'Page 1234')
    resources = {'Font': {'B': font}}
    root, inner, other = pdf.add(), pdf.add(), pdf.add()

    def page(parent, text, square, **entries):
        content = text_op(text, 40, 90) + b'0 g %d %d 20 20 re f\n' % square
        return pdf.add(dict({'Type': Name('Page'), 'Parent': parent, 'Contents': pdf.add(Stream({}, content))}, **entries))
    p1 = page(inner, 'Page 1', (10, 10))
    p2 = page(inner, 'Page 2', (270, 10), Rotate=180)
    p3 = page(root, 'Page 3', (10, 170))
    p4 = page(other, 'Page 4', (10, 10), CropBox=[0, 0, 200, 150])
    pdf.set(inner, {'Type': Name('Pages'), 'Parent': root, 'Kids': [p1, p2], 'Count': 2, 'Rotate': 0})
    pdf.set(other, {'Type': Name('Pages'), 'Parent': root, 'Kids': [p4], 'Count': 1, 'MediaBox': [0, 0, 200, 300],
                    'Rotate': 270})
    pdf.set(root, {'Type': Name('Pages'), 'Kids': [inner, p3, other], 'Count': 4, 'MediaBox': [0, 0, 300, 200],
                   'Resources': resources, 'Rotate': 90})
    catalog = pdf.add({'Type': Name('Catalog'), 'Pages': root})
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {'pages': [
        {'mediaBox': [0, 0, 300, 200], 'rotation': 0, 'text': 'Page 1', 'grid': True},
        {'mediaBox': [0, 0, 300, 200], 'rotation': 180, 'text': 'Page 2', 'grid': True},
        {'mediaBox': [0, 0, 300, 200], 'rotation': 90, 'text': 'Page 3', 'grid': True},
        {'mediaBox': [0, 0, 200, 300], 'cropBox': [0, 0, 200, 150], 'rotation': 270, 'text': 'Page 4', 'grid': True}]}


def damaged(make_file, damage):
    data, facts = make_file()
    return damage(data), dict(facts, damaged=True)


@case('structure', 'damaged-xref-offsets', 'The offsets of the cross-reference table are all 7 bytes off: the reader '
      'has to find the objects again.', ['damaged', 'xref-table'])
def damaged_xref_offsets():
    def damage(data):
        start = int(re.findall(rb'startxref\n(\d+)', data)[-1])
        table = data[start:].split(b'trailer')[0]
        moved = re.sub(rb'(\d{10}) 00000 n', lambda m: b'%010d 00000 n' % (int(m.group(1)) + 7), table)
        return data[:start] + moved + data[start + len(table):]
    return damaged(xref_table, damage)


@case('structure', 'damaged-no-xref', 'The file ends after the last object: no cross-reference table, trailer or '
      'startxref.', ['damaged'])
def damaged_no_xref():
    data, facts = damaged(xref_table, lambda data: data[:data.rindex(b'xref\n0 ')])
    return data, dict(facts, unconfirmedBy={'pdftotext': 'finds no trailer and so no catalog (Ghostscript finds it '
                                                         'among the objects)'})


@case('structure', 'damaged-stream-length', 'Two pages whose content streams have a wrong /Length, one too long and '
      'one too short.', ['damaged', 'stream'])
def damaged_stream_length():
    pdf = Pdf('1.4')
    font = box_font(pdf, 'Too long short')
    pages = pdf.add()
    kids = []
    for text in ('Too long', 'Too short'):
        contents = pdf.add(Stream({}, text_op(text, 20, 120) + b'0 g 20 20 50 50 re f\n', compress=False))
        kids.append(pdf.add({'Type': Name('Page'), 'Parent': pages, 'MediaBox': [0, 0, 300, 200],
                             'Resources': {'Font': {'B': font}}, 'Contents': contents}))
    pdf.set(pages, {'Type': Name('Pages'), 'Kids': kids, 'Count': 2})
    catalog = pdf.add({'Type': Name('Catalog'), 'Pages': pages})
    data = pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]})
    for i, change in ((0, 30), (1, -20)):
        found = list(re.finditer(rb'/Length (\d+) >>\nstream\n(BT /B 24 Tf)', data))[i]
        length = b'%d' % (int(found.group(1)) + change)
        # the offsets of the cross-reference table stay right only with as many digits
        assert len(length) == len(found.group(1))
        data = data[:found.start(1)] + length + data[found.end(1):]
    return data, {'pages': page_facts('Too long', 'Too short'), 'damaged': True,
                  'unconfirmedBy': {'pdftotext': 'does not look for endstream before the end of a stream that is too '
                                                 'long, and reads the rest of the file as contents of page 1'}}


# ------------------------------------------------------------------------------------------------------------ text

@case('text', 'standard-fonts', 'The standard fonts without font programs: WinAnsiEncoding with umlauts, the euro '
      'and dashes, StandardEncoding, and Symbol with its built-in encoding.', ['standard-font', 'winansi', 'symbol'])
def standard_fonts():
    pdf = Pdf('1.4')
    fonts = {'H': pdf.add({'Type': Name('Font'), 'Subtype': Name('Type1'), 'BaseFont': Name('Helvetica'),
                           'Encoding': Name('WinAnsiEncoding')}),
             'T': pdf.add({'Type': Name('Font'), 'Subtype': Name('Type1'), 'BaseFont': Name('Times-Bold'),
                           'Encoding': Name('WinAnsiEncoding')}),
             'C': pdf.add({'Type': Name('Font'), 'Subtype': Name('Type1'), 'BaseFont': Name('Courier')}),
             'S': pdf.add({'Type': Name('Font'), 'Subtype': Name('Type1'), 'BaseFont': Name('Symbol')})}
    content = (b'BT /H 14 Tf 20 160 Td (Gr\xfc\xdfe \x96 20 \x80) Tj ET\n'
               b'BT /T 14 Tf 20 130 Td (\x84Zitat\x93 \x97 Stra\xdfe) Tj ET\n'
               b'BT /C 14 Tf 20 100 Td (Courier 12345) Tj ET\n'
               b'BT /S 14 Tf 20 70 Td (abgdpS\xa5\xb3\xd6\xc5) Tj ET\n')
    catalog, _ = single_page(pdf, content, resources={'Font': fonts})
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {
        'pages': page_facts('Grüße – 20 € „Zitat“ — Straße Courier 12345 αβγδπΣ∞≥√⊕', grid=False)}


@case('text', 'zapfdingbats', 'ZapfDingbats without a font program, with its built-in encoding: check marks, stars, '
      'circled digits and arrows.', ['standard-font', 'zapfdingbats'])
def zapfdingbats():
    pdf = Pdf('1.4')
    font = pdf.add({'Type': Name('Font'), 'Subtype': Name('Type1'), 'BaseFont': Name('ZapfDingbats')})
    catalog, _ = single_page(pdf, b'BT /Z 18 Tf 20 120 Td (34Hn\xac\xad\xd5) Tj ET\n', resources={'Font': {'Z': font}})
    # the characters of Adobe's table of ZapfDingbats to Unicode (zapfdingbats.txt): a19 a20 a35 a71 a120 a121 a160
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {
        'pages': page_facts('✓✔★■①②→', grid=False),
        'unconfirmedBy': {'Ghostscript': 'writes the character codes, not the characters (34Hn...)',
                          'pdftotext': 'maps the codes to other characters'}}


@case('text', 'differences', 'A standard font with an encoding of /Differences: glyph names of the Adobe Glyph List '
      'and uniXXXX names.', ['standard-font', 'differences', 'glyph-names'])
def differences():
    pdf = Pdf('1.4')
    # widths of their own, as Helvetica has no glyph uni0414 whose width readers could take
    widths = {32: 278, 65: 556, 66: 556, 67: 600, 68: 556, 69: 556, 120: 500, 121: 500, 122: 500}
    font = pdf.add({'Type': Name('Font'), 'Subtype': Name('Type1'), 'BaseFont': Name('Helvetica'),
                    'Encoding': {'Type': Name('Encoding'), 'BaseEncoding': Name('WinAnsiEncoding'),
                                 'Differences': [65, Name('eacute'), Name('Lslash'), Name('uni0414'), Name('Euro'),
                                                 Name('section')]},
                    'FirstChar': 32, 'LastChar': 122, 'Widths': [widths.get(c, 0) for c in range(32, 123)]})
    catalog, _ = single_page(pdf, b'BT /F 18 Tf 20 120 Td (ABCDE xyz) Tj ET\n', resources={'Font': {'F': font}})
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {'pages': page_facts('éŁД€§ xyz', grid=False)}


def tounicode_cmap(entries):
    lines = [b'/CIDInit /ProcSet findresource begin 12 dict begin begincmap',
             b'/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def /CMapName /Corpus-UCS def',
             b'/CMapType 2 def 1 begincodespacerange <0000> <FFFF> endcodespacerange']
    lines += entries
    lines += [b'endcmap CMapName currentdict /CMap defineresource pop end end']
    return b'\n'.join(lines) + b'\n'


@case('text', 'tounicode', 'A Type 0 font (Identity-H) without a font program whose text comes from its ToUnicode '
      'CMap: single codes, ranges, a code for several characters and characters outside the BMP.', ['type0-font', 'tounicode'])
def tounicode():
    pdf = Pdf('1.4')
    cmap = tounicode_cmap([
        b'3 beginbfchar <0001> <0048> <0002> <00660066> <0003> <D83DDE00> endbfchar',
        b'2 beginbfrange <0010> <0014> <0061> <0020> <0022> [<0031> <0032> <03A9>] endbfrange'])
    cid_font = pdf.add({'Type': Name('Font'), 'Subtype': Name('CIDFontType2'), 'BaseFont': Name('CorpusSans'),
                        'CIDSystemInfo': {'Registry': 'Adobe', 'Ordering': 'Identity', 'Supplement': 0},
                        'FontDescriptor': pdf.add({'Type': Name('FontDescriptor'), 'FontName': Name('CorpusSans'),
                                                   'Flags': 32, 'FontBBox': [0, -200, 1000, 800], 'ItalicAngle': 0,
                                                   'Ascent': 800, 'Descent': -200, 'CapHeight': 700, 'StemV': 80}),
                        'DW': 600})
    font = pdf.add({'Type': Name('Font'), 'Subtype': Name('Type0'), 'BaseFont': Name('CorpusSans'),
                    'Encoding': Name('Identity-H'), 'DescendantFonts': [cid_font], 'ToUnicode': pdf.add(Stream({}, cmap))})
    content = b'BT /F 16 Tf 20 120 Td <0001001000110012> Tj ET BT /F 16 Tf 20 95 Td <0002> Tj ET ' \
              b'BT /F 16 Tf 20 70 Td <00130014> Tj ET BT /F 16 Tf 20 45 Td <002000210022> Tj ET BT /F 16 Tf 20 20 Td <0003> Tj ET\n'
    catalog, _ = single_page(pdf, content, resources={'Font': {'F': font}})
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {
        'pages': page_facts('Habc ff de 12Ω 😀', grid=False),
        'referenceNote': 'Ghostscript and pdftotext write U+1F600 as two surrogates in UTF-8 (CESU-8); they are '
                         'joined before the text is compared.'}


@case('text', 'actual-text', 'Text replaced by /ActualText: a word drawn as single letters and a word hyphenated '
      'at the end of a line.', ['actualtext', 'marked-content', 'type3-font'])
def actual_text():
    pdf = Pdf('1.4')
    font = box_font(pdf, 'Example hyphen-ated')
    content = (b'/Span << /ActualText (Example) >> BDC\n' + text_op('E x a m p l e', 20, 140) + b'EMC\n' +
               b'/Span << /ActualText (hyphenated) >> BDC\n' + text_op('hyphen-', 20, 100) + text_op('ated', 20, 70) + b'EMC\n')
    catalog, _ = single_page(pdf, content, resources={'Font': {'B': font}})
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {
        'pages': page_facts('Example hyphenated'),
        'unconfirmedBy': {'Ghostscript': 'reads the glyphs instead of /ActualText, which replaces the text of the '
                                         'marked content (ISO 32000-2, 14.9.4): E x a m p l e hyphen- ated'}}


@case('text', 'type3-glyph-names', 'A Type 3 font whose glyphs are found by their names, with a font matrix that '
      'is not 1/1000 and text rendering with rise, spacing and scaling.', ['type3-font', 'text-state'])
def type3_glyph_names():
    pdf = Pdf('1.4')
    procs = {'A': pdf.add(Stream({}, b'1 0 0 0 1 1 d1 0 0 1 1 re f', compress=False)),
             'B': pdf.add(Stream({}, b'1 0 0 0 1 1 d1 0 0 m 1 0 l 0.5 1 l f', compress=False))}
    font = pdf.add({'Type': Name('Font'), 'Subtype': Name('Type3'), 'FontBBox': [0, 0, 1, 1],
                    'FontMatrix': [1, 0, 0, 1, 0, 0], 'CharProcs': procs,
                    'Encoding': {'Type': Name('Encoding'), 'Differences': [65, Name('A'), Name('B')]},
                    'FirstChar': 65, 'LastChar': 66, 'Widths': [1.2, 1.2], 'Resources': {}})
    content = b'BT /G 30 Tf 20 120 Td (ABBA) Tj 0 -50 Td 3 Ts 1 Tc 80 Tz (BAB) Tj ET\n'
    catalog, _ = single_page(pdf, content, resources={'Font': {'G': font}})
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {'pages': page_facts('ABBA BAB')}


# -------------------------------------------------------------------------------------------------------- graphics

@case('graphics', 'paths-and-colors', 'Fills and strokes in gray, RGB and CMYK: curves, the even-odd rule, dashes, '
      'caps, joins and a nested clip.', ['path', 'device-colors', 'clip', 'dash'])
def paths_and_colors():
    pdf = Pdf('1.4')
    content = (b'0.75 g 10 110 80 80 re f\n'
               b'1 0 0 rg 110 150 m 150 190 l 190 150 l 150 110 l h f\n'
               b'0 0 1 0 k 210 110 m 290 110 l 220 190 l 250 110 l 280 190 l h f*\n'
               b'0 0 0.5 RG 8 w 1 J 1 j 20 20 m 60 80 l 100 20 l S\n'
               b'0 g 3 w [6 4] 2 d 120 30 m 190 30 l S\n'
               b'q 210 10 80 80 re W n 250 50 m 250 72 232 90 210 90 c 188 90 170 72 170 50 c 170 28 188 10 210 10 c '
               b'232 10 250 28 250 50 c W n 0 0.6 0 rg 200 0 100 100 re f Q\n')
    catalog, _ = single_page(pdf, content)
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {'pages': page_facts('')}


def exponential(c0, c1, n=1):
    return {'FunctionType': 2, 'Domain': [0, 1], 'C0': c0, 'C1': c1, 'N': n}


@case('graphics', 'shadings', 'Axial and radial shadings with Extend, a function-based shading with a sampled '
      'function, and a stitching function.', ['shading', 'function'])
def shadings():
    pdf = Pdf('1.4')
    samples = bytes(int(255 * (x / 3) * (y / 3)) for y in range(4) for x in range(4))
    sampled = pdf.add(Stream({'FunctionType': 0, 'Domain': [0, 1, 0, 1], 'Range': [0, 1], 'Size': [4, 4],
                              'BitsPerSample': 8}, samples))
    shading = {
        'Ax': {'ShadingType': 2, 'ColorSpace': Name('DeviceRGB'), 'Coords': [10, 0, 140, 0],
               'Function': exponential([1, 0, 0], [0, 0, 1]), 'Extend': [True, True]},
        'Ra': {'ShadingType': 3, 'ColorSpace': Name('DeviceGray'), 'Coords': [220, 150, 5, 220, 150, 45],
               'Function': {'FunctionType': 3, 'Domain': [0, 1], 'Functions': [exponential([0], [1]), exponential([1], [0.3])],
                            'Bounds': [0.5], 'Encode': [0, 1, 0, 1]}, 'Extend': [False, True]},
        'Fn': {'ShadingType': 1, 'ColorSpace': Name('DeviceGray'), 'Domain': [0, 1, 0, 1],
               'Matrix': [130, 0, 0, 80, 160, 10], 'Function': sampled}}
    content = (b'q 10 110 140 80 re W n /Ax sh Q\n'
               b'q 160 100 130 100 re W n /Ra sh Q\n'
               b'q 160 10 130 80 re W n /Fn sh Q\n'
               b'q 10 10 140 80 re W n 0.5 0 0 1 10 0 cm /Ax sh Q\n')
    catalog, _ = single_page(pdf, content, resources={'Shading': shading})
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {'pages': page_facts('')}


@case('graphics', 'transparency', 'Constant opacity, the blend modes Multiply and Screen, a knockout-free '
      'transparency group and a luminosity soft mask.', ['transparency', 'blend-mode', 'soft-mask', 'group'])
def transparency():
    pdf = Pdf('1.4')
    mask_group = pdf.add(Stream({'Type': Name('XObject'), 'Subtype': Name('Form'), 'BBox': [0, 0, 300, 200],
                                 'Group': {'S': Name('Transparency'), 'CS': Name('DeviceGray')},
                                 'Resources': {'Shading': {'M': {'ShadingType': 2, 'ColorSpace': Name('DeviceGray'),
                                                                 'Coords': [200, 0, 290, 0], 'Function': exponential([1], [0])}}}},
                                b'/M sh\n'))
    group = pdf.add(Stream({'Type': Name('XObject'), 'Subtype': Name('Form'), 'BBox': [0, 0, 300, 200],
                            'Group': {'S': Name('Transparency'), 'I': True}},
                           b'0 0 1 rg 20 110 60 60 re f 1 1 0 rg 50 130 60 60 re f\n'))
    states = {'A': {'Type': Name('ExtGState'), 'ca': 0.5, 'CA': 0.5},
              'M': {'Type': Name('ExtGState'), 'BM': Name('Multiply')},
              'S': {'Type': Name('ExtGState'), 'BM': Name('Screen')},
              'G': {'Type': Name('ExtGState'), 'ca': 0.6},
              'K': {'Type': Name('ExtGState'), 'SMask': {'Type': Name('Mask'), 'S': Name('Luminosity'), 'G': mask_group}}}
    content = (b'1 0 0 rg 10 10 80 80 re f q /A gs 0 0 1 rg 50 40 80 80 re f Q\n'
               b'0.9 0.6 0.2 rg 140 10 60 90 re f q /M gs 0.2 0.6 0.9 rg 160 30 60 60 re f Q '
               b'q /S gs 0.5 0 0.5 rg 150 60 40 40 re f Q\n'
               b'q /G gs /Grp Do Q\n'
               b'q /K gs 0 0.5 0 rg 200 110 90 80 re f Q\n')
    catalog, _ = single_page(pdf, content, resources={'ExtGState': states, 'XObject': {'Grp': group}})
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {'pages': page_facts('')}


@case('graphics', 'patterns', 'A colored and an uncolored tiling pattern with a pattern matrix, and a shading '
      'pattern.', ['pattern', 'tiling-pattern', 'shading-pattern'])
def patterns():
    pdf = Pdf('1.4')
    colored = pdf.add(Stream({'Type': Name('Pattern'), 'PatternType': 1, 'PaintType': 1, 'TilingType': 1,
                              'BBox': [0, 0, 20, 20], 'XStep': 20, 'YStep': 20, 'Resources': {}},
                             b'1 0 0 rg 0 0 10 10 re f 0 0 1 rg 10 10 10 10 re f\n'))
    uncolored = pdf.add(Stream({'Type': Name('Pattern'), 'PatternType': 1, 'PaintType': 2, 'TilingType': 2,
                                'BBox': [0, 0, 16, 16], 'XStep': 16, 'YStep': 16, 'Resources': {},
                                'Matrix': [0.7071, 0.7071, -0.7071, 0.7071, 0, 0]},
                               b'0 0 m 16 8 l 0 16 l f\n'))
    shading = pdf.add({'PatternType': 2, 'Shading': {'ShadingType': 2, 'ColorSpace': Name('DeviceRGB'),
                                                       'Coords': [200, 0, 290, 0], 'Function': exponential([0, 1, 0], [1, 0, 1])}})
    content = (b'/Pattern cs /P1 scn 10 10 90 180 re f\n'
               b'/Cs cs 0 0.4 0.8 /P2 scn 110 10 80 180 re f\n'
               b'/Pattern cs /P3 scn 200 10 90 180 re f\n')
    resources = {'Pattern': {'P1': colored, 'P2': uncolored, 'P3': shading},
                 'ColorSpace': {'Cs': [Name('Pattern'), Name('DeviceRGB')]}}
    catalog, _ = single_page(pdf, content, resources=resources)
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {'pages': page_facts('')}


@case('graphics', 'form-xobjects', 'A form XObject drawn three times with other transformations, with a matrix of '
      'its own, a bounding box that clips, and a form within it.', ['form-xobject', 'matrix', 'bbox'])
def form_xobjects():
    pdf = Pdf('1.4')
    inner = pdf.add(Stream({'Type': Name('XObject'), 'Subtype': Name('Form'), 'BBox': [0, 0, 20, 20]},
                           b'1 0 0 rg 0 0 40 40 re f\n'))
    form = pdf.add(Stream({'Type': Name('XObject'), 'Subtype': Name('Form'), 'BBox': [0, 0, 60, 60],
                           'Matrix': [1, 0, 0, 1, 5, 5], 'Resources': {'XObject': {'I': inner}}},
                          b'0 0 1 rg 0 0 60 60 re f 0.9 g 10 10 40 40 re f q 1 0 0 1 20 20 cm /I Do Q\n'))
    content = (b'q 1 0 0 1 10 10 cm /F Do Q\n'
               b'q 2 0 0 1.5 90 10 cm /F Do Q\n'
               b'q 0.7071 0.7071 -0.7071 0.7071 250 60 cm /F Do Q\n')
    catalog, _ = single_page(pdf, content, resources={'XObject': {'F': form}})
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {'pages': page_facts('')}


# ---------------------------------------------------------------------------------------------------------- images

def png_rows(width, height, pixel, components, filters):
    """Image rows with the PNG filters (1 Sub, 2 Up, 4 Paeth) in turn, as /Predictor 15 has them."""
    raw = [bytes(c for x in range(width) for c in pixel(x, y)) for y in range(height)]
    out = bytearray()
    for y, row in enumerate(raw):
        f = filters[y % len(filters)]
        prior = raw[y - 1] if y else bytes(len(row))
        line = bytearray()
        for i, value in enumerate(row):
            a = row[i - components] if i >= components else 0
            b, c = prior[i], prior[i - components] if i >= components else 0
            if f == 1:
                line.append((value - a) % 256)
            elif f == 2:
                line.append((value - b) % 256)
            else:
                p = a + b - c
                pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
                predictor = a if pa <= pb and pa <= pc else b if pb <= pc else c
                line.append((value - predictor) % 256)
        out += bytes([f]) + line
    return bytes(out)


@case('images', 'flate-images', 'Images with Flate and the PNG predictors, 4-bit gray, an indexed palette of 2 '
      'bits, a stencil mask with /Decode, and an image with a soft mask.', ['image', 'predictor', 'indexed', 'image-mask', 'smask'])
def flate_images():
    pdf = Pdf('1.4')
    rgb = png_rows(32, 24, lambda x, y: (x * 8, y * 10, 255 - x * 8), 3, [1, 2, 4])
    images = {
        'Rgb': pdf.add(Stream({'Type': Name('XObject'), 'Subtype': Name('Image'), 'Width': 32, 'Height': 24,
                               'ColorSpace': Name('DeviceRGB'), 'BitsPerComponent': 8,
                               'DecodeParms': {'Predictor': 15, 'Colors': 3, 'Columns': 32}}, rgb)),
        'Gray': pdf.add(Stream({'Type': Name('XObject'), 'Subtype': Name('Image'), 'Width': 16, 'Height': 4,
                                'ColorSpace': Name('DeviceGray'), 'BitsPerComponent': 4},
                               bytes(((2 * x) << 4 | (2 * x + 1)) for y in range(4) for x in range(8)))),
        'Pal': pdf.add(Stream({'Type': Name('XObject'), 'Subtype': Name('Image'), 'Width': 8, 'Height': 8,
                               'ColorSpace': [Name('Indexed'), Name('DeviceRGB'), 3, bytes.fromhex('FF000000FF000000FFFFFF00')],
                               'BitsPerComponent': 2},
                              bytes(sum(((x + y) % 4) << (6 - 2 * x) for x in range(4)) for y in range(8) for half in range(2)))),
        'Mask': pdf.add(Stream({'Type': Name('XObject'), 'Subtype': Name('Image'), 'Width': 8, 'Height': 8,
                                'ImageMask': True, 'Decode': [1, 0]},
                               bytes(0b10101010 if y % 2 else 0b01010101 for y in range(8)))),
        'Soft': pdf.add(Stream({'Type': Name('XObject'), 'Subtype': Name('Image'), 'Width': 16, 'Height': 16,
                                'ColorSpace': Name('DeviceRGB'), 'BitsPerComponent': 8,
                                'SMask': pdf.add(Stream({'Type': Name('XObject'), 'Subtype': Name('Image'), 'Width': 16,
                                                         'Height': 16, 'ColorSpace': Name('DeviceGray'), 'BitsPerComponent': 8},
                                                        bytes(x * 16 for y in range(16) for x in range(16))))},
                               bytes([0, 0, 200] * 256)))}
    content = (b'q 96 0 0 72 10 115 cm /Rgb Do Q\n'
               b'q 160 0 0 40 120 140 cm /Gray Do Q\n'
               b'q 80 0 0 80 10 10 cm /Pal Do Q\n'
               b'0.8 0 0 rg q 60 0 0 60 110 20 cm /Mask Do Q\n'
               b'1 1 0 rg 190 10 100 100 re f q 100 0 0 100 190 10 cm /Soft Do Q\n')
    catalog, _ = single_page(pdf, content, resources={'XObject': images})
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {'pages': page_facts('')}


@case('images', 'jpeg-images', 'Baseline and progressive JPEG images in RGB and gray, encoded by Pillow, one of '
      'them with /Decode inverted.', ['image', 'dct'])
def jpeg_images():
    from PIL import Image
    pdf = Pdf('1.4')

    def jpeg(mode, progressive):
        image = Image.new(mode, (48, 32))
        image.putdata([((x * 5, y * 8, 120) if mode == 'RGB' else (x * 5 + y * 2) % 256) for y in range(32) for x in range(48)])
        out = io.BytesIO()
        options = {'subsampling': 0} if mode == 'RGB' else {}
        image.save(out, 'JPEG', quality=90, progressive=progressive, **options)
        return out.getvalue()

    def image(data, color_space, decode=None):
        entries = {'Type': Name('XObject'), 'Subtype': Name('Image'), 'Width': 48, 'Height': 32,
                   'ColorSpace': Name(color_space), 'BitsPerComponent': 8, 'Filter': Name('DCTDecode')}
        if decode:
            entries['Decode'] = decode
        return pdf.add(Stream(entries, data, compress=False))
    images = {'Rb': image(jpeg('RGB', False), 'DeviceRGB'), 'Rp': image(jpeg('RGB', True), 'DeviceRGB'),
              'Gb': image(jpeg('L', False), 'DeviceGray'), 'Gi': image(jpeg('L', False), 'DeviceGray', [1, 0])}
    content = b'q 135 0 0 90 10 105 cm /Rb Do Q q 135 0 0 90 155 105 cm /Rp Do Q ' \
              b'q 135 0 0 90 10 5 cm /Gb Do Q q 135 0 0 90 155 5 cm /Gi Do Q\n'
    catalog, _ = single_page(pdf, content, resources={'XObject': images})
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {'pages': page_facts('')}


# ------------------------------------------------------------------------------------------------------ encryption

def encrypted(revision, user, owner, label, pdf=None, extend=None, **options):
    """A page with label, a title in /Info, encrypted; extend(pdf, catalog, page) adds objects and returns facts."""
    pdf = pdf or Pdf('2.0' if revision == 6 else '1.7' if revision == 5 else '1.6' if revision == 4 else '1.4')
    font = box_font(pdf, label)
    catalog, page = single_page(pdf, text_op(label, 10, 120, 18) + b'0.3 g 20 20 100 50 re f\n', resources={'Font': {'B': font}})
    info = pdf.add({'Title': 'Encrypted title', 'Author': 'Corpus'})
    facts = extend(pdf, catalog, page) if extend else {}
    # all permissions, so that tools that keep to them (pdftotext) extract the text
    encryption = Encryption(revision, user, owner, FILE_ID, permissions=-4, **options)
    pdf.encryption = encryption
    encrypt_ref = pdf.add(UnencryptedDict(encryption.dictionary()))
    data = pdf.write({'Root': catalog, 'Info': info, 'Encrypt': encrypt_ref, 'ID': [FILE_ID, FILE_ID]})
    return data, dict({'pages': page_facts(label), 'title': 'Encrypted title', 'password': user or None, 'ownerPassword': owner}, **facts)


class UnencryptedDict(dict):
    """The encryption dictionary, whose strings are not encrypted."""
    unencrypted = True


class UnencryptedStream(Stream):
    """A stream that is not encrypted: metadata with /EncryptMetadata false."""
    unencrypted = True


def cleartext_metadata(pdf, catalog, page):
    """XMP metadata that is not encrypted. (Not the Identity crypt filter: Ghostscript and xpdf do not know /Crypt.)"""
    xmp = ('<?xpacket begin="﻿" id="W5M0MpCehiHzreSzNTczkc9d"?><x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF '
           'xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description rdf:about="" '
           'xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title><rdf:Alt><rdf:li xml:lang="x-default">Cleartext '
           'metadata</rdf:li></rdf:Alt></dc:title></rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end="w"?>')
    pdf.objects[catalog.number]['Metadata'] = pdf.add(UnencryptedStream(
        {'Type': Name('Metadata'), 'Subtype': Name('XML')}, xmp.encode('utf-8'), compress=False))
    return {'metadataText': 'Cleartext metadata'}


class EmbeddedFileStream(Stream):
    """The data of an embedded file, which /EFF encrypts."""


class CryptFilterStream(EmbeddedFileStream):
    """An embedded file with a crypt filter of its own, /StdCF, as Acrobat writes them: /Filter [/Crypt /FlateDecode]
    and /DecodeParms [<< /Name /StdCF >> null]."""


def attachment_with_crypt_filter(pdf, catalog, page):
    """One embedded file with a crypt filter of its own."""
    name_, text = 'crypt-filter.txt', 'Attachment with its own crypt filter'
    data = text.encode('ascii')
    stream = pdf.add(CryptFilterStream({'Type': Name('EmbeddedFile'), 'Subtype': Name('text/plain'),
                                        'Params': {'Size': len(data)}}, data))
    files = [name_, pdf.add({'Type': Name('Filespec'), 'F': name_, 'UF': name_, 'EF': {'F': stream}})]
    pdf.objects[catalog.number]['Names'] = {'EmbeddedFiles': {'Names': files}}
    return {'attachments': [{'name': name_, 'text': text}]}


def attachments(pdf, catalog, page):
    """Two embedded files in the EmbeddedFiles name tree, one with /Type /EmbeddedFile and one without (it is
    optional)."""
    files, facts = [], []
    for name_, text, typed in (('typed.txt', 'Attachment with a type', True), ('untyped.txt', 'Attachment without a type', False)):
        data = text.encode('ascii')
        entries = {'Type': Name('EmbeddedFile')} if typed else {}
        stream = pdf.add(EmbeddedFileStream(dict(entries, Subtype=Name('text/plain'), Params={'Size': len(data)}), data))
        files += [name_, pdf.add({'Type': Name('Filespec'), 'F': name_, 'UF': name_, 'EF': {'F': stream}})]
        facts.append({'name': name_, 'text': text})
    pdf.objects[catalog.number]['Names'] = {'EmbeddedFiles': {'Names': files}}
    return {'attachments': facts}


def named_destination(pdf, catalog, page):
    """An outline item to a destination named in the name tree: a string in an array."""
    outlines, item = pdf.add(), pdf.add()
    pdf.set(item, {'Title': 'Named destination', 'Parent': outlines, 'Dest': 'target'})
    pdf.set(outlines, {'Type': Name('Outlines'), 'First': item, 'Last': item, 'Count': 1})
    pdf.objects[catalog.number].update({'Outlines': outlines, 'Names': {'Dests': {'Names': ['target', [page, Name('Fit')]]}}})
    return {'outlines': [{'title': 'Named destination', 'level': 0, 'page': 1}]}


@case('encryption', 'rc4-40', 'RC4 with a 40-bit key (revision 2) and an empty user password.', ['encryption', 'rc4'])
def rc4_40():
    return encrypted(2, '', 'owner', 'RC4 40 bits')


@case('encryption', 'rc4-128', 'RC4 with a 128-bit key (revision 3) and a user password.', ['encryption', 'rc4'])
def rc4_128():
    return encrypted(3, 'user', 'owner', 'RC4 128 bits')


@case('encryption', 'aes-128', 'AES-128 in a crypt filter (revision 4) and a user password.', ['encryption', 'aes'])
def aes_128():
    return encrypted(4, 'user', 'owner', 'AES 128 bits')


@case('encryption', 'aes-256', 'AES-256 (revision 6) with a user password of characters outside ASCII.', ['encryption', 'aes'])
def aes_256():
    return encrypted(6, 'Grüße€', 'Owner-ß', 'AES 256 bits')


@case('encryption', 'aes-256-r5', 'AES-256 in revision 5, the Adobe extension to PDF 1.7: the passwords hashed with '
      'SHA-256 once, without the rounds of revision 6.', ['encryption', 'aes'])
def aes_256_r5():
    return encrypted(5, 'user', 'owner', 'AES 256 bits R5')


@case('encryption', 'rc4-40-high-numbers', 'RC4 with a 40-bit key in revision 3 without /Length (40 bits by default), '
      'objects numbered from 70000 with generation 300 (the key of each object takes three bytes of its number and two '
      'of its generation), and an outline to a destination named in the name tree.',
      ['encryption', 'rc4', 'named-destination'])
def rc4_40_high_numbers():
    return encrypted(3, 'user', 'owner', 'RC4 40 bits R3', pdf=Pdf('1.4', first=70000, generation=300),
                     extend=named_destination, length=5, length_entry=False)


@case('encryption', 'aes-128-cleartext-metadata', 'AES-128 in a crypt filter with /EncryptMetadata false: the XMP '
      'metadata is not encrypted.', ['encryption', 'aes', 'metadata'])
def aes_128_cleartext_metadata():
    return encrypted(4, 'user', 'owner', 'AES 128 cleartext', extend=cleartext_metadata, encrypt_metadata=False)


@case('encryption', 'rc4-crypt-filter', 'RC4 with a 128-bit key in a crypt filter (revision 4, the key length in the '
      'crypt filter only) with /EncryptMetadata false.', ['encryption', 'rc4', 'metadata'])
def rc4_crypt_filter():
    return encrypted(4, 'user', 'owner', 'RC4 crypt filter', pdf=Pdf('1.5'), extend=cleartext_metadata, cfm='V2',
                     encrypt_metadata=False)


@case('encryption', 'rc4-40-crypt-filter', 'RC4 with a 40-bit key in a crypt filter (revision 4, /Length 5 in bytes '
      'in the crypt filter only).', ['encryption', 'rc4', 'crypt-filter'])
def rc4_40_crypt_filter():
    data, facts = encrypted(4, 'user', 'owner', 'RC4 40 crypt filter', pdf=Pdf('1.5'), cfm='V2', length=5)
    # Ghostscript opens RC4 crypt filters with 128-bit keys only, whatever their /Length: no grid, the text confirmed
    # by pdftotext only
    facts['pages'] = page_facts('RC4 40 crypt filter', grid=False)
    facts['notOpenedBy'] = {'Ghostscript': 'opens RC4 crypt filters with 128-bit keys only'}
    return data, facts


@case('encryption', 'aes-128-embedded-files-only', 'AES-128 for the embedded files only (/EFF, revision 4): the pages '
      'and strings are not encrypted (/StmF and /StrF /Identity), the file opens without a password, and its two '
      'embedded files, one without /Type, need the password (/AuthEvent /EFOpen).', ['encryption', 'aes', 'attachment'])
def aes_128_embedded_files_only():
    data, facts = encrypted(4, 'user', 'owner', 'AES 128 attachments', extend=attachments, embedded_files_only=True)
    facts['password'] = None
    facts['embeddedFilesPassword'] = 'user'
    # xpdf 4.00 reports "Incorrect password", also with the password
    facts['notOpenedBy'] = {'pdftotext': 'does not open documents whose embedded files only are encrypted'}
    return data, facts


@case('encryption', 'aes-128-embedded-file-crypt-filter', 'AES-128 for the embedded files only (/EFF, revision 4, '
      '/EncryptMetadata false) as Acrobat writes it: the embedded file has a crypt filter of its own (/Filter [/Crypt '
      '/FlateDecode]), so its data is encrypted with the file key itself, not with a key made from its object number '
      '(ISO 32000-2, 7.6.3.1, Algorithm 1 b).', ['encryption', 'aes', 'attachment', 'crypt-filter'])
def aes_128_embedded_file_crypt_filter():
    data, facts = encrypted(4, 'user', 'owner', 'AES 128 crypt filter', extend=attachment_with_crypt_filter,
                            embedded_files_only=True, encrypt_metadata=False)
    facts['password'] = None
    facts['embeddedFilesPassword'] = 'user'
    facts['notOpenedBy'] = {'pdftotext': 'does not open documents whose embedded files only are encrypted'}
    return data, facts


# ------------------------------------------------------------------------------------------------------ navigation

@case('navigation', 'outlines-and-links', 'Three pages with nested outlines (open and closed), destinations by '
      'name in the name tree and in /Dests, and links to a page and to a URI.', ['outline', 'link', 'named-destination'])
def outlines_and_links():
    pdf = Pdf('1.4')
    font = box_font(pdf, 'Chapter 123')
    pages = pdf.add()
    kids = []
    for i in range(3):
        kids.append(pdf.add({'Type': Name('Page'), 'Parent': pages, 'MediaBox': [0, 0, 300, 200],
                             'Resources': {'Font': {'B': font}},
                             'Contents': pdf.add(Stream({}, text_op('Chapter %d' % (i + 1), 40, 120)))}))
    pdf.set(pages, {'Type': Name('Pages'), 'Kids': kids, 'Count': 3})
    link_page = pdf.add({'Type': Name('Annot'), 'Subtype': Name('Link'), 'Rect': [40, 110, 200, 150], 'Border': [0, 0, 0],
                         'Dest': [kids[2], Name('XYZ'), 0, 200, 0]})
    link_uri = pdf.add({'Type': Name('Annot'), 'Subtype': Name('Link'), 'Rect': [40, 20, 200, 60], 'Border': [0, 0, 0],
                        'A': {'S': Name('URI'), 'URI': b'https://example.com/corpus'}})
    pdf.objects[kids[0].number]['Annots'] = [link_page, link_uri]
    outlines = pdf.add()
    first, second, sub = pdf.add(), pdf.add(), pdf.add()
    pdf.set(first, {'Title': 'Chapter 1', 'Parent': outlines, 'Next': second, 'Dest': [kids[0], Name('Fit')]})
    pdf.set(second, {'Title': 'Chapter 2', 'Parent': outlines, 'Prev': first, 'First': sub, 'Last': sub, 'Count': -1,
                     'Dest': Name('two')})
    pdf.set(sub, {'Title': 'Chapter 3 – named', 'Parent': second, 'A': {'S': Name('GoTo'), 'D': 'three'}})
    pdf.set(outlines, {'Type': Name('Outlines'), 'First': first, 'Last': second, 'Count': 2})
    dests = pdf.add({'two': [kids[1], Name('Fit')]})
    names = pdf.add({'Dests': {'Names': ['three', [kids[2], Name('FitH'), 200]]}})
    catalog = pdf.add({'Type': Name('Catalog'), 'Pages': pages, 'Outlines': outlines, 'Dests': dests, 'Names': names,
                       'PageMode': Name('UseOutlines')})
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {
        'pages': page_facts('Chapter 1', 'Chapter 2', 'Chapter 3'),
        'outlines': [{'title': 'Chapter 1', 'level': 0, 'page': 1}, {'title': 'Chapter 2', 'level': 0, 'page': 2, 'open': False},
                     {'title': 'Chapter 3 – named', 'level': 1, 'page': 3}],
        'links': [{'page': 1, 'targetPage': 3}, {'page': 1, 'uri': 'https://example.com/corpus'}]}


@case('navigation', 'acroform', 'A form with a text field, a check box, radio buttons and a combo box, with their '
      'values and appearance streams in a font of their own.', ['acroform', 'appearance'])
def acroform():
    pdf = Pdf('1.4')
    font = box_font(pdf, 'Alice Two')
    pages = pdf.add()
    page = pdf.add()

    def appearance(content, width, height):
        return pdf.add(Stream({'Type': Name('XObject'), 'Subtype': Name('Form'), 'BBox': [0, 0, width, height],
                               'Resources': {'Font': {'B': font}}}, content))
    text = pdf.add({'FT': Name('Tx'), 'T': 'name', 'V': 'Alice', 'Type': Name('Annot'), 'Subtype': Name('Widget'),
                    'Rect': [20, 150, 160, 180], 'P': page, 'F': 4, 'DA': '/B 18 Tf 0 g',
                    'AP': {'N': appearance(b'0.9 g 0 0 140 30 re f 0 g ' + text_op('Alice', 4, 8, 18), 140, 30)}})
    on, off = appearance(b'0 g 2 2 16 16 re f', 20, 20), appearance(b'0 G 1 w 0.5 0.5 19 19 re S', 20, 20)
    check = pdf.add({'FT': Name('Btn'), 'T': 'agree', 'V': Name('Yes'), 'AS': Name('Yes'), 'Type': Name('Annot'),
                     'Subtype': Name('Widget'), 'Rect': [200, 155, 220, 175], 'P': page, 'F': 4,
                     'AP': {'N': {'Yes': on, 'Off': off}}})
    radio = pdf.add()
    buttons = []
    for i, state in enumerate(('A', 'B')):
        buttons.append(pdf.add({'Parent': radio, 'Type': Name('Annot'), 'Subtype': Name('Widget'), 'P': page, 'F': 4,
                                'Rect': [20 + 40 * i, 100, 40 + 40 * i, 120], 'AS': Name(state if state == 'B' else 'Off'),
                                'AP': {'N': {state: on, 'Off': off}}}))
    pdf.set(radio, {'FT': Name('Btn'), 'Ff': 49152, 'T': 'choice', 'V': Name('B'), 'Kids': buttons})
    combo = pdf.add({'FT': Name('Ch'), 'Ff': 131072, 'T': 'number', 'V': 'Two', 'Opt': ['One', 'Two', 'Three'],
                     'Type': Name('Annot'), 'Subtype': Name('Widget'), 'Rect': [20, 40, 160, 70], 'P': page, 'F': 4,
                     'DA': '/B 18 Tf 0 g', 'AP': {'N': appearance(b'0.9 g 0 0 140 30 re f 0 g ' + text_op('Two', 4, 8, 18), 140, 30)}})
    pdf.set(page, {'Type': Name('Page'), 'Parent': pages, 'MediaBox': [0, 0, 300, 200], 'Resources': {},
                   'Annots': [text, check] + buttons + [combo], 'Contents': pdf.add(Stream({}, b''))})
    pdf.set(pages, {'Type': Name('Pages'), 'Kids': [page], 'Count': 1})
    catalog = pdf.add({'Type': Name('Catalog'), 'Pages': pages,
                       'AcroForm': {'Fields': [text, check, radio, combo], 'DR': {'Font': {'B': font}}, 'DA': '/B 18 Tf 0 g'}})
    return pdf.write({'Root': catalog, 'ID': [FILE_ID, FILE_ID]}), {
        'pages': [{'mediaBox': [0, 0, 300, 200], 'rotation': 0, 'text': None, 'grid': True}],
        'fields': [{'name': 'name', 'value': 'Alice'}, {'name': 'agree', 'value': 'Yes'},
                   {'name': 'choice', 'value': 'B'}, {'name': 'number', 'value': 'Two'}],
        'textNote': 'The text of the page is that of the appearance streams of the fields, which text extraction '
                    'may or may not read; it is not checked.'}


# ------------------------------------------------------------------------------------------------- other producers

def type1_charstring(ops):
    """A Type 1 charstring of (numbers..., operator) tuples, encrypted with r = 4330 and lenIV 4."""
    codes = {'hsbw': [13], 'rlineto': [5], 'rmoveto': [21], 'closepath': [9], 'endchar': [14]}
    plain = bytearray(b'\x00\x00\x00\x00')
    for op in ops:
        *numbers, operator = op
        for v in numbers:
            if -107 <= v <= 107:
                plain.append(v + 139)
            elif 108 <= v <= 1131:
                v -= 108
                plain += bytes([247 + (v >> 8), v & 0xFF])
            elif -1131 <= v <= -108:
                v = -v - 108
                plain += bytes([251 + (v >> 8), v & 0xFF])
            else:
                plain += b'\xff' + struct.pack('>i', v)
        plain += bytes(codes[operator])
    r, out = 4330, bytearray()
    for b in plain:
        c = b ^ (r >> 8)
        r = ((c + r) * 52845 + 22719) & 0xFFFF
        out.append(c)
    return bytes(out)


def box(width, height):
    return type1_charstring([(0, 700, 'hsbw'), (60, 0, 'rmoveto'), (width, 0, 'rlineto'), (0, height, 'rlineto'),
                             (-width, 0, 'rlineto'), ('closepath',), ('endchar',)])


@case('producers', 'ghostscript-pdfwrite', 'Written by Ghostscript (pdfwrite) from a PostScript program with a Type 1 '
      'font of its own, which Ghostscript embeds as a CFF font (FontFile3), with an axial shading and an image.',
      ['producer-ghostscript', 'cff-font', 'shading', 'image'], )
def ghostscript_pdfwrite():
    glyphs = {'A': box(580, 700), 'B': box(580, 500), 'C': box(300, 700),
              'space': type1_charstring([(0, 300, 'hsbw'), ('endchar',)]),
              '.notdef': type1_charstring([(0, 700, 'hsbw'), ('endchar',)])}
    charstrings = ' '.join('/%s <%s> def' % (n, cs.hex()) for n, cs in glyphs.items())
    program = (
        '%!PS-Adobe-3.0\n<< /PageSize [300 200] >> setpagedevice\n'
        '/CorpusBoxes 12 dict begin /FontType 1 def /FontName /CorpusBoxes def /PaintType 0 def\n'
        '/FontMatrix [0.001 0 0 0.001 0 0] def /FontBBox [0 0 700 700] def\n'
        '/Encoding 256 array def 0 1 255 { Encoding exch /.notdef put } for\n'
        'Encoding 32 /space put Encoding 65 /A put Encoding 66 /B put Encoding 67 /C put\n'
        '/Private 8 dict dup begin /lenIV 4 def /Subrs 0 array def /BlueValues [] def end def\n'
        '/CharStrings 8 dict dup begin ' + charstrings + ' end def\n'
        'currentdict end definefont pop\n'
        '/CorpusBoxes findfont 30 scalefont setfont 20 130 moveto (ABBA CAB) show\n'
        'gsave 150 20 130 80 rectclip << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [150 0 280 0] '
        '/Function << /FunctionType 2 /Domain [0 1] /C0 [1 0.5 0] /C1 [0 0.5 1] /N 1 >> >> shfill grestore\n'
        'gsave 20 20 translate 100 80 scale 16 8 8 [16 0 0 8 0 0] { <' + ''.join('%02x' % ((x * 16 + y * 8) % 256) for y in range(8) for x in range(16)) + '> } image grestore\n'
        'showpage\n')
    return ('postscript', program), {'pages': page_facts('ABBA CAB')}


# ------------------------------------------------------------------------------------------------------ references

def normalize(text):
    return ' '.join(unicodedata.normalize('NFC', text).split())


def run(args):
    return subprocess.run(args, capture_output=True, timeout=120)


def ghostscript_pages(gs, path, password, directory):
    """Text (txtwrite) and an 8 x 8 grid of mean gray of each page, and what Ghostscript reported."""
    # without -q, which keeps Ghostscript from reporting what it repaired
    base = [gs, '-dNOPAUSE', '-dBATCH', '-dSAFER', '-dUseCropBox'] + (['-sPDFPassword=' + password] if password else [])
    txt = run(base + ['-sDEVICE=txtwrite', '-sOutputFile=' + os.path.join(directory, 't%d.txt'), path])
    ppm = run(base + ['-sDEVICE=ppmraw', '-r%d' % (DPI * SUPERSAMPLING), '-dTextAlphaBits=4', '-dGraphicsAlphaBits=4',
                      '-sOutputFile=' + os.path.join(directory, 'p%d.ppm'), path])
    texts, grids = [], []
    n = 1
    while os.path.exists(os.path.join(directory, 'p%d.ppm' % n)):
        t = os.path.join(directory, 't%d.txt' % n)
        texts.append(decode(open(t, 'rb').read()) if os.path.exists(t) else '')
        grids.append(gray_grid(os.path.join(directory, 'p%d.ppm' % n)))
        n += 1
    messages = (txt.stdout + txt.stderr + ppm.stdout + ppm.stderr).decode('latin-1')
    return texts, grids, messages


def gray_grid(ppm):
    """The mean gray (0.3 R + 0.59 G + 0.11 B) of 8 x 8 cells of a page rendered at 8 x 36 dpi. The cells are those of
    the page at 36 dpi (column x of a page w pixels wide: x * w // 8 to (x + 1) * w // 8), with w and h of 36 dpi."""
    from PIL import Image, ImageStat
    image = Image.open(ppm).convert('RGB')
    assert image.width % SUPERSAMPLING == 0 and image.height % SUPERSAMPLING == 0, image.size
    width, height = image.width // SUPERSAMPLING, image.height // SUPERSAMPLING
    rows = []
    for gy in range(GRID):
        row = []
        for gx in range(GRID):
            box = [v * SUPERSAMPLING for v in (gx * width // GRID, gy * height // GRID, (gx + 1) * width // GRID, (gy + 1) * height // GRID)]
            r, g, b = ImageStat.Stat(image.crop(box)).mean
            row.append(round(0.3 * r + 0.59 * g + 0.11 * b))
        rows.append(''.join('%02x' % v for v in row))
    return {'width': width, 'height': height, 'rows': rows}


def pdftotext_pages(tool, path, password, count, owner=False):
    """The text of each page in the order of the content streams (-raw), without the guesses of the layout; with
    the user or the owner password."""
    if password and os.name == 'nt':
        # pdftotext takes the password in the ANSI code page of Windows: pass the characters whose bytes there are
        # the UTF-8 of the password, which the security handler of revision 6 wants (ASCII is the same in both)
        try:
            password = password.encode('utf-8').decode(locale.getencoding())
        except UnicodeDecodeError:
            pass
    texts = []
    for n in range(1, count + 1):
        result = run([tool, '-enc', 'UTF-8', '-raw', '-f', str(n), '-l', str(n)] + (['-opw' if owner else '-upw', password] if password else []) + [path, '-'])
        texts.append(decode(result.stdout))
    return texts


def decode(output):
    """UTF-8 of the tools, in which they write characters outside the BMP as two surrogates (CESU-8)."""
    text = output.decode('utf-8', errors='surrogatepass')
    return text.encode('utf-16-le', errors='surrogatepass').decode('utf-16-le', errors='replace')


def dumps(value, indent=0):
    """JSON with short arrays on one line, so that the diffs of the references are short too."""
    pad = '  ' * indent
    inline = json.dumps(value, ensure_ascii=False)
    if isinstance(value, dict) and value:
        return '{\n' + ',\n'.join('%s  %s: %s' % (pad, json.dumps(k), dumps(v, indent + 1)) for k, v in value.items()) + '\n' + pad + '}'
    if isinstance(value, list) and (any(isinstance(v, (dict, list)) for v in value) or len(inline) > 100):
        return '[\n' + ',\n'.join(pad + '  ' + dumps(v, indent + 1) for v in value) + '\n' + pad + ']'
    return inline


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    parser.add_argument('--gs', required=True, help='the Ghostscript executable')
    parser.add_argument('--pdftotext', default='pdftotext', help='pdftotext of xpdf or poppler')
    parser.add_argument('--rewrite', action='store_true', help='write the PDF files again')
    parser.add_argument('cases', nargs='*', help='only these cases (category/name)')
    args = parser.parse_args()
    sys.stdout.reconfigure(encoding='utf-8')
    gs_version = run([args.gs, '--version']).stdout.decode().strip()
    pdftotext_version = (run([args.pdftotext, '-v']).stderr or run([args.pdftotext, '-v']).stdout).decode().splitlines()[0]
    problems = []
    for category, name_, description, features, make in CASES:
        key = category + '/' + name_
        if args.cases and key not in args.cases:
            continue
        os.makedirs(os.path.join(HERE, category), exist_ok=True)
        path = os.path.join(HERE, category, name_ + '.pdf')
        data, facts = make()
        producer = 'corpus.py'
        if isinstance(data, tuple):
            producer = 'Ghostscript %s (pdfwrite) from a PostScript program of corpus.py' % gs_version
            if args.rewrite or not os.path.exists(path):
                with tempfile.TemporaryDirectory() as tmp:
                    ps = os.path.join(tmp, 'program.ps')
                    open(ps, 'w', encoding='latin-1').write(data[1])
                    result = run([args.gs, '-q', '-dNOPAUSE', '-dBATCH', '-dSAFER', '-sDEVICE=pdfwrite',
                                  '-dCompatibilityLevel=1.7', '-sOutputFile=' + path, ps])
                    if result.returncode != 0:
                        raise SystemExit(key + ': ' + result.stderr.decode('latin-1'))
        elif args.rewrite or not os.path.exists(path):
            open(path, 'wb').write(data)
        password = facts.get('password')

        # a file that Ghostscript cannot open has no grids, and only pdftotext confirms its text; one that pdftotext
        # cannot open has its text confirmed by Ghostscript only
        gs_opens = 'Ghostscript' not in facts.get('notOpenedBy', {})
        xpdf_opens = 'pdftotext' not in facts.get('notOpenedBy', {})

        def references(file, page_facts_, label, password_=password, owner=False):
            """Renders and reads the pages of a file with the tools; reports where they read other text."""
            if gs_opens:
                with tempfile.TemporaryDirectory() as tmp:
                    gs_texts, grids_, messages_ = ghostscript_pages(args.gs, file, password_, tmp)
            else:
                gs_texts, grids_, messages_ = None, [None] * len(page_facts_), ''
            xpdf_texts = pdftotext_pages(args.pdftotext, file, password_, len(page_facts_), owner) if xpdf_opens else None
            if len(grids_) != len(page_facts_):
                problems.append('%s: Ghostscript shows %d pages, %d expected (%s)' % (label, len(grids_), len(page_facts_), messages_.strip()))
                return None, messages_
            for i, page_ in enumerate(page_facts_):
                text = page_['text']
                if text is None:
                    continue
                for tool, texts in (('Ghostscript', gs_texts), ('pdftotext', xpdf_texts)):
                    if texts is not None and tool not in facts.get('unconfirmedBy', {}) and normalize(texts[i]) != normalize(text):
                        problems.append('%s page %d: %s reads %r, expected %r' % (label, i + 1, tool, normalize(texts[i]), text))
            return grids_, messages_

        grids, messages = references(path, facts['pages'], key)
        if grids is None:
            continue
        if facts.get('ownerPassword'):
            # the tools open the file with the owner password too
            references(path, facts['pages'], key + ' with the owner password', facts['ownerPassword'], owner=True)
        pages = []
        for i, page in enumerate(facts['pages']):
            entry = {k: v for k, v in page.items() if k != 'grid'}
            if page['grid']:
                entry['grid'] = grids[i]
            pages.append(entry)
        expected = {'description': description, 'features': features, 'producer': producer}
        expected.update({k: v for k, v in facts.items() if k not in ('pages', 'versions')})
        expected['pages'] = pages
        if 'versions' in facts:
            expected['versions'] = []
            for n, version in enumerate(facts['versions']):
                with tempfile.TemporaryDirectory() as tmp:
                    prefix = os.path.join(tmp, 'version.pdf')
                    with open(path, 'rb') as f:
                        open(prefix, 'wb').write(f.read()[:version['length']])
                    references(prefix, version['pages'], '%s version %d' % (key, n + 1))
                expected['versions'].append({'length': version['length'], 'pages': [{'text': p['text']} for p in version['pages']]})
        expected['ghostscriptReportedProblems'] = bool(re.search(r'(?i)error|warning|repair', messages))
        if facts.get('damaged') and not expected['ghostscriptReportedProblems']:
            problems.append(key + ': damaged, but Ghostscript reported nothing')
        if not facts.get('damaged') and expected['ghostscriptReportedProblems']:
            problems.append('%s: Ghostscript reported: %s' % (key, messages.strip()[:300]))
        expected['references'] = ('text checked with Ghostscript %s (txtwrite) and %s; grids of mean gray from '
                                  'Ghostscript %s (ppmraw, %d dpi, alpha bits 4), %d x %d cells of the page at %d dpi, '
                                  'gray = 0.3 R + 0.59 G + 0.11 B'
                                  % (gs_version, pdftotext_version, gs_version, DPI * SUPERSAMPLING, GRID, GRID, DPI))
        with open(os.path.join(HERE, category, name_ + '.json'), 'w', encoding='utf-8', newline='\n') as f:
            f.write(dumps(expected) + '\n')
        print('%-40s %d page(s)' % (key, len(pages)))
    for p in problems:
        print('PROBLEM', p)
    return 1 if problems else 0


if __name__ == '__main__':
    sys.exit(main())
