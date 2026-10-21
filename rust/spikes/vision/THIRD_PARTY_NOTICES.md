# Third-party notices for the native vision spike

## JPEG

JPEG decoding uses `turbojpeg` 1.5.1 (MIT) and `turbojpeg-sys` 1.2.0, statically
linking its unmodified libjpeg-turbo 3.1.0 source. This software is based in part
on the work of the Independent JPEG Group. The library requires both the IJG
and Modified BSD notices. Copies from the pinned crate source are in
[licenses](licenses/): `libjpeg-turbo-LICENSE.md`, `libjpeg-README.ijg`, and
`turbojpeg-MIT.txt`. No Pillow JPEG library or Python DLL is loaded by Rust.

## Numerical reference for compatible resampling

`src/images.rs` also follows Pillow's Adobe CMYK JPEG inversion and its
rounded CMYK-to-RGB conversion (`JpegImagePlugin.py`, `libImaging/Convert.c`).

`src/resample.rs` reproduces the u8 resize behavior of Pillow 12.3.0:
fixed-point coefficients, horizontal intermediate rounding/clipping, then
vertical rounding. Reference source:
https://github.com/python-pillow/Pillow/blob/12.3.0/src/libImaging/Resample.c
This is a Rust implementation; it does not load or embed Python/Pillow.

Pillow's license notice, from the installed 12.3.0 license:

The Python Imaging Library (PIL) is

    Copyright © 1997-2011 by Secret Labs AB
    Copyright © 1995-2011 by Fredrik Lundh and contributors

Pillow is the friendly PIL fork. It is

    Copyright © 2010 by Jeffrey 'Alex' Clark and contributors

Like PIL, Pillow is licensed under the open source MIT-CMU License:

By obtaining, using, and/or copying this software and/or its associated
documentation, you agree that you have read, understood, and will comply
with the following terms and conditions:

Permission to use, copy, modify and distribute this software and its
documentation for any purpose and without fee is hereby granted,
provided that the above copyright notice appears in all copies, and that
both that copyright notice and this permission notice appear in supporting
documentation, and that the name of Secret Labs AB or the author not be
used in advertising or publicity pertaining to distribution of the software
without specific, written prior permission.

SECRET LABS AB AND THE AUTHOR DISCLAIMS ALL WARRANTIES WITH REGARD TO THIS
SOFTWARE, INCLUDING ALL IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS.
IN NO EVENT SHALL SECRET LABS AB OR THE AUTHOR BE LIABLE FOR ANY SPECIAL,
INDIRECT OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES WHATSOEVER RESULTING FROM
LOSS OF USE, DATA OR PROFITS, WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE
OR OTHER TORTIOUS ACTION, ARISING OUT OF OR IN CONNECTION WITH THE USE OR
PERFORMANCE OF THIS SOFTWARE.
