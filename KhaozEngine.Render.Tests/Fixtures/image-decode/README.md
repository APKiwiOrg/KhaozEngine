# Bounded image decode fixtures

- `rgba{8,16}-interlace{0,1}.png` contains the repeated RGBA pixel from the Task 8a review probe, encoded with and without Adam7.
- `rgb444-progressive{0,1}.jpg` contains the constant RGB review image with 4:4:4 sampling in sequential and progressive form.
- `rgb420-progressive{0,1}.jpg` was encoded from a constant 96 by 80 PPM image with libjpeg-turbo cjpeg, quality 90 and 4:2:0 sampling.
- `palette2.png` is a generated 95 by 80 indexed PNG with two-bit samples, partial final bytes and palette alpha.
