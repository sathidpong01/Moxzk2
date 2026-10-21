Synthetic JPEG regression corpus, not owner pages. Original pixels are 9×5 RGB,
with channel values `(47*x+83*y)%256`, `(97*x+23*y)%256`, `(11*x+137*y)%256`.
`gray.jpg` uses the second channel. Pillow 12.3.0 saved quality 93: RGB 4:2:0,
RGB 4:4:4 progressive, and grayscale. The CMYK fixture adds a fourth channel
`(53*x+37*y)%256`, saved with Adobe CMYK conventions. Each `.rgb` is Pillow's independently
decoded RGB8 result in row order. JPEG libjpeg-turbo 3.1.4.1 reference; native
bundled libjpeg-turbo 3.1.0 must reproduce every byte. No runtime Python use.
