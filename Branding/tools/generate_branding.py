"""Regenerate banner/about with Inter. Python + Pillow; logo assets are opt-in.

The intro is generated separately by make_talon_intro.py.
"""
from pathlib import Path
import argparse
import json
import xml.etree.ElementTree as ET
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / 'Branding'
CREAM = '#F3EFE4'
BLACK = '#0B0B0B'
GRAY = '#8A8A8A'
DARK = '#3A3A3A'
FONTS = OUT / 'fonts'
SCALE = 3

# Broad roots, concave inner curves and sharp hooked tips. The central
# claw continues into the download arrow; no studio eagle geometry is used.
PATHS = [
    [('M',125,100),('L',310,100),('Q',170,350,365,540),
     ('Q',55,470,90,260),('Z',)],
    [('M',408,60),('L',590,60),('Q',470,195,542,310),
     ('L',625,385),('Q',550,378,525,346),('L',525,620),
     ('L',690,620),('L',512,920),('L',334,620),('L',445,620),
     ('L',445,350),('Q',350,205,408,60),('Z',)],
    [('M',720,100),('L',910,100),('Q',960,400,655,540),
     ('Q',810,320,720,100),('Z',)],
]

# Wider central stem and fewer changes of direction for the smallest entries.
SMALL_PATHS = [PATHS[0],
    [('M',405,60),('L',600,60),('Q',465,220,555,355),
     ('L',555,600),('L',715,600),('L',512,920),('L',309,600),
     ('L',425,600),('L',425,355),('Q',335,205,405,60),('Z',)],
    PATHS[2]]

def path_data(commands):
    return ' '.join(c[0] + ' '.join(str(v) for v in c[1:]) for c in commands)

def polygon(commands, scale):
    pts = []
    for c in commands:
        if c[0] in ('M','L'):
            p = (c[1],c[2]); pts.append(p)
        elif c[0] == 'Q':
            start = pts[-1]
            for n in range(1,49):
                t = n/48
                pts.append(((1-t)**2*start[0]+2*(1-t)*t*c[1]+t*t*c[3],
                            (1-t)**2*start[1]+2*(1-t)*t*c[2]+t*t*c[4]))
    return [(round(x*scale),round(y*scale)) for x,y in pts]

def logo(size, simplified=False):
    canvas = Image.new('RGBA',(3072,3072))
    d = ImageDraw.Draw(canvas)
    for p in SMALL_PATHS if simplified else PATHS:
        d.polygon(polygon(p,3),fill=CREAM)
    return canvas.resize((size,size),Image.Resampling.LANCZOS)


def icon(size):
    mark = logo(3072, simplified=size <= 32)
    # Crop actual alpha bounds before scaling; preserve a one-pixel margin
    # at 16 px and approximately 94% coverage at the other sizes.
    mark = mark.crop(mark.getchannel('A').getbbox())
    margin = max(1, round(size * .03))
    mark.thumbnail((size - 2*margin, size - 2*margin), Image.Resampling.LANCZOS)
    canvas = Image.new('RGBA', (size, size))
    canvas.alpha_composite(mark, ((size-mark.width)//2, (size-mark.height)//2))
    return canvas

def font(size, weight='Regular'):
    return ImageFont.truetype(str(FONTS / f'Inter-{weight}.ttf'),round(size*SCALE))

def text(draw,xy,label,size,fill=CREAM,weight='Regular',spacing=0,center=False):
    f=font(size,weight)
    width=sum(f.getlength(c) for c in label)+spacing*SCALE*(len(label)-1) if spacing else f.getlength(label)
    x,y=xy[0]*SCALE,xy[1]*SCALE
    if center: x-=width/2
    if spacing:
        for c in label:
            draw.text((x,y),c,font=f,fill=fill,anchor='ls')
            x+=f.getlength(c)+spacing*SCALE
    else: draw.text((x,y),label,font=f,fill=fill,anchor='ls')

def save_canvas(canvas,name,size):
    canvas.resize(size,Image.Resampling.LANCZOS).save(OUT/name)

def make_logo_assets():
    svg = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1024 1024" width="1024" height="1024" role="img" aria-labelledby="title desc">\n<title id="title">Mecu Talon</title>\n<desc id="desc">Three geometric talons; the central talon forms a downward download arrow.</desc>\n'
    svg += '\n'.join(f'<path fill="{CREAM}" d="{path_data(p)}"/>' for p in PATHS)+'\n</svg>\n'
    (OUT/'talon-logo.svg').write_text(svg,encoding='utf-8')
    mark=logo(1024)
    mark.save(OUT/'logo-transparente.png')
    # Explicit per-size images ensure all six ICO entries are present.
    sizes=[16,32,48,64,128,256]
    icons=[icon(n) for n in sizes]
    icons[-1].save(OUT/'mecu-talon.ico',format='ICO',sizes=[(n,n) for n in sizes],append_images=icons[:-1])

def make_images():
    banner=Image.new('RGB',(1200*SCALE,200*SCALE),BLACK)
    banner.paste(logo(182*SCALE),(24*SCALE,9*SCALE),logo(182*SCALE))
    d=ImageDraw.Draw(banner)
    d.line((231*SCALE,44*SCALE,231*SCALE,156*SCALE),fill=DARK,width=SCALE)
    text(d,(265,80),'Mecu Talon',59,weight='SemiBold')
    text(d,(267,130),'Download Manager',26,weight='Light',spacing=2.2)
    text(d,(268,171),'by MECU Interactive',13,GRAY)
    save_canvas(banner,'app-banner.png',(1200,200))
    about=Image.new('RGB',(600*SCALE,400*SCALE),BLACK)
    about.paste(logo(190*SCALE),(205*SCALE,6*SCALE),logo(190*SCALE))
    d=ImageDraw.Draw(about)
    text(d,(300,239),'Mecu Talon',43,weight='SemiBold',center=True)
    text(d,(300,280),'Download Manager',20,weight='Light',spacing=1.7,center=True)
    text(d,(300,318),'v1.0',14,GRAY,center=True)
    d.line((235*SCALE,343*SCALE,365*SCALE,343*SCALE),fill=DARK,width=SCALE)
    text(d,(300,378),'MECU Interactive',14,GRAY,center=True)
    save_canvas(about,'about.png',(600,400))


def validate(include_logo_assets=False):
    result={}
    images = [('app-banner.png',(1200,200)),('about.png',(600,400))]
    if include_logo_assets:
        images.append(('logo-transparente.png',(1024,1024)))
    for name,size in images:
        with Image.open(OUT/name) as im:
            im.load(); assert im.size==size
            result[name]={'size':list(im.size),'mode':im.mode}
    if not include_logo_assets:
        return result
    with Image.open(OUT/'mecu-talon.ico') as ico:
        assert ico.ico.sizes()=={(n,n) for n in [16,32,48,64,128,256]}
        result['mecu-talon.ico']={}
        for n in [16,32,48,64,128,256]:
            im=ico.ico.getimage((n,n))
            bounds=im.getchannel('A').getbbox()
            coverage=max(bounds[2]-bounds[0],bounds[3]-bounds[1])/n
            assert .875 <= coverage <= .97
            if n == 16:
                assert bounds[0]>=1 and bounds[1]>=1 and bounds[2]<=15 and bounds[3]<=15
            result['mecu-talon.ico'][str(n)]={'mode':im.mode,'alpha_bounds':list(bounds),'coverage':coverage}
    ET.parse(OUT/'talon-logo.svg')
    return result

if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--include-logo-assets', action='store_true',
                        help='Also regenerate the SVG, transparent logo and ICO.')
    args=parser.parse_args()
    OUT.mkdir(exist_ok=True)
    if args.include_logo_assets:
        make_logo_assets()
    make_images()
    print(json.dumps(validate(args.include_logo_assets),indent=2))
