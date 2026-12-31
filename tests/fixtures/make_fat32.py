"""Builds fat32.img.gz, a FAT32 test image with long file names, using pyfatfs
(an independent FAT implementation) so the C# reader is checked against it.

    python -m venv venv && venv/Scripts/pip install pyfatfs
    venv/Scripts/python make_fat32.py fat32.img.gz
"""
import gzip, os, shutil, sys, tempfile
from pyfatfs.PyFat import PyFat
from pyfatfs.PyFatFS import PyFatFS

out = sys.argv[1]
tmp = os.path.join(tempfile.mkdtemp(), "fat32.img")
size = 40 * 1024 * 1024
with open(tmp, "wb") as f:
    f.truncate(size)

pf = PyFat()
pf.mkfs(tmp, fat_type=PyFat.FAT_TYPE_FAT32, size=size, sector_size=512, number_of_fats=2, label="TESTFAT")
pf.close()

fs = PyFatFS(tmp)
fs.makedirs("/save")
fs.makedirs("/Contents/registered/000000A1/0123456789abcdef0123456789abcdef.nca")
fs.writebytes("/save/0000000000000001", bytes(range(256)) * 40)          # 10240 bytes
fs.writebytes("/save/8000000000000010", b"account")
fs.writebytes("/SHORT.TXT", b"short")
fs.writebytes("/lower.txt", b"lower")
fs.writebytes("/A very long file name with spaces.bin", b"x" * 5000)
# Split NCA: archive-bit directory with 00, 01 parts
fs.writebytes("/Contents/registered/000000A1/0123456789abcdef0123456789abcdef.nca/00", b"A" * 3000)
fs.writebytes("/Contents/registered/000000A1/0123456789abcdef0123456789abcdef.nca/01", b"B" * 1000)
# A big directory to force a multi-cluster directory
fs.makedirs("/many")
for i in range(150):
    fs.writebytes("/many/file_number_%03d_with_long_name.dat" % i, str(i).encode())
fs.close()

with open(tmp, "rb") as src, gzip.open(out, "wb", compresslevel=9) as dst:
    shutil.copyfileobj(src, dst)
print("wrote", out, os.path.getsize(out), "bytes")
