"""Generate synthetic pages for the GUI audit; no user images are used."""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

out = Path(__file__).resolve().parent / "ui_flow" / "input"
out.mkdir(parents=True, exist_ok=True)
font = ImageFont.truetype("C:/Windows/Fonts/arial.ttf", 30)
for number, width in [(1, 700), (2, 500), (3, 700)]:
    img = Image.new("RGB", (width, 900), "#dce6ed")
    draw = ImageDraw.Draw(img)
    draw.rectangle((20, 20, width-20, 880), outline="black", width=4)
    draw.ellipse((45, 100, width-45, 340), fill="white", outline="black", width=3)
    draw.text((80, 175), f"Hello from page {number}!", fill="black", font=font)
    draw.text((80, 220), "We meet again.", fill="black", font=font)
    draw.rectangle((65, 470, width-65, 560), fill="black")
    draw.text((85, 490), "REPAIR TEST", fill="white", font=font)
    draw.text((65, 730), f"PAGE {number} / {width}px", fill="black", font=font)
    img.save(out / f"page_{number:02d}.png")
print(out)
