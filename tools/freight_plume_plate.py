"""Publish the side, underside and release views made by blender_freight_plume_review.py."""

import argparse
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw, ImageFont, ImageOps


BG, PANEL = '#152029', '#25313a'
PAPER, MUTED, LINE = '#eef1e8', '#b4c3c6', '#47616a'
AQUA, AMBER = '#4fe1d5', '#ffc376'


def face(size, bold=False):
    system = Path('/System/Library/Fonts/Supplemental')
    f = system/('Arial Bold.ttf' if bold else 'Arial.ttf')
    return ImageFont.truetype(str(f) if f.is_file() else ('DejaVuSans-Bold.ttf' if bold else 'DejaVuSans.ttf'), size)


def label(pen, xy, text, size, color=PAPER, bold=False):
    pen.text(xy, text, font=face(size, bold), fill=color, anchor='lt')


def render_plate(views, packed, sprite, output):
    page = Image.new('RGB', (2176, 1480), BG)
    pen = ImageDraw.Draw(page)
    label(pen,(44,35),'FOR ALL KERBALKIND   /   SEASON TWO',22,AQUA,True)
    label(pen,(40,75),'Jamestown freight descent',64,PAPER,True)
    label(pen,(44,160),'Flight hardware at its stock attachment positions',26,MUTED)
    # The unmodified KSP billboard sprite is shown once, separate from the wire overlays.
    tex = Image.open(sprite).convert('RGB').resize((66,66),Image.Resampling.LANCZOS)
    base = Image.new('RGB',tex.size,BG)
    page.paste(ImageChops.screen(base,tex),(1194,41))
    label(pen,(1280,56),'Stock Spark exhaust sprite',25,PAPER,True)
    for y, color, caption in ((110,AMBER,'Full-thrust particle envelope, including 3° gimbal'),
                              (152,AQUA,'20° exhaust clearance plus 3° gimbal')):
        pen.line((1205,y+7,1250,y+7),fill=color,width=5)
        label(pen,(1280,y),caption,24,MUTED)

    def panel(x, y, w, h, path, title, caption, fill=False):
        image = Image.open(path).convert('RGB')
        if fill:
            artwork = ImageOps.fit(image,(w,h),method=Image.Resampling.LANCZOS,centering=(.5,.57))
        else:
            bg = image.getpixel((0,0))
            diff = ImageChops.difference(Image.new('RGB',image.size,bg),image).convert('L')
            bounds = diff.point(lambda n: 255 if n>7 else 0).getbbox()
            if bounds:
                x0,y0,x1,y1=bounds
                image=image.crop((max(0,x0-15),max(0,y0-15),min(image.width,x1+15),min(image.height,y1+15)))
            image.thumbnail((w-26,h-18),Image.Resampling.LANCZOS)
            artwork=Image.new('RGB',(w,h),bg)
            artwork.paste(image,((w-image.width)//2,(h-image.height)//2))
        page.paste(artwork,(x,y))
        pen.rectangle((x,y+h,x+w-1,y+h+95),fill=PANEL)
        label(pen,(x+18,y+h+13),title,31,PAPER,True)
        label(pen,(x+19,y+h+59),caption,21,MUTED)

    panel(42,220,1034,512,views/'engine-detail.png','Tractor · outboard engine mounts',
          'The stock Spark bells point 23° outboard. Both braces stay behind the shoe.',True)
    panel(1100,220,1034,512,views/'jib-below.png','Lifting jib · underside',
          'The widening envelope clears the jib by at least 0.20 m through release.')
    panel(42,856,681,354,views/'tractor-release.png','Frame after stock undock',
          'The sling and upper port lift with the four engines.')
    panel(747,856,681,354,packed/'freight-a.png','Sea Dragon Yard A · packed',
          'Both freight frames fit with 0.137 m minimum shroud clearance.')
    panel(1452,856,682,354,views/'hall-below.png','Heavy power hall · underside',
          'The four landing shoes clear the wider exhaust guard by 0.236 m.')
    pen.line((42,1340,2134,1340),fill=LINE,width=2)
    label(pen,(44,1364),'Four stock 48-7S Sparks',29,PAPER,True)
    label(pen,(44,1420),'Near-field outlines show the first 1.35 m of exhaust. Measurements include the exported solids and native stock fittings.',23,MUTED)
    label(pen,(1275,1368),'0.321 m to stock particles',26,AMBER,True)
    label(pen,(1690,1368),'0.297 m to the wider guard',26,AQUA,True)
    output.parent.mkdir(parents=True,exist_ok=True)
    page.save(output,quality=93,subsampling=0,optimize=True)


if __name__ == '__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--views',type=Path,required=True)
    p.add_argument('--packed',type=Path,required=True)
    p.add_argument('--ksp-root',type=Path,required=True)
    p.add_argument('--output',type=Path,required=True)
    args=p.parse_args()
    render_plate(args.views,args.packed,args.ksp_root/'GameData/Squad/FX/rocketplume2.dds',args.output)
