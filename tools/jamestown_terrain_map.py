"""Draw a landing chart from the stock Mun's sampled south-polar terrain and measured sunlight."""
import argparse
import csv
from math import atan2, ceil, cos, degrees, floor, hypot, radians, sin
from pathlib import Path

import matplotlib
matplotlib.use("Agg")
import matplotlib.patheffects as effects
import matplotlib.pyplot as plt
import numpy as np
from matplotlib.colors import LinearSegmentedColormap
from matplotlib.patches import Circle

from yard_site import DAYLIGHT, HABITAT_PAD, LATITUDE, LONGITUDE, MUN_RADIUS


PAPER, INK, SOFT = "#f4f1e7", "#1f3033", "#536463"
SITE, RIM, WHITE = "#ffc269", "#98e3d7", "#fffaf0"
SURVEY_DIR = Path(__file__).resolve().parent / "data/jamestown-approach"
# Stock 25 m terrain samples on the two crater floors and the crest on the straight approach.
NEAR_FLOOR = (-82.60527463, 26.38815170)
NEAR_RIM = (-82.95343287, 23.31170992)
OTHER_LANDMARKS = (
    ("Eastern floor",(-82.79148592,29.74569921),(8,-12)),
    ("Northern pit",(-81.91056331,24.96546208),(8,7)),
    ("Northwest hollow",(-82.53365491,20.75430079),(-8,8)),
)
ROCK = LinearSegmentedColormap.from_list("polar relief", ("#536468", "#7d8786", "#a9aba2", "#cfccbd"))
HALO = [effects.withStroke(linewidth=2.8, foreground="#233236")]


def project(latitude, longitude, origin):
    """Azimuthal equidistant coordinates in datum metres, east right and true north up at the origin."""
    origin_lat, origin_lon = np.radians(origin)
    lat, dl = np.radians(latitude), np.radians(longitude) - origin_lon
    east = np.cos(lat) * np.sin(dl)
    north = np.cos(origin_lat)*np.sin(lat) - np.sin(origin_lat)*np.cos(lat)*np.cos(dl)
    dot = np.sin(origin_lat)*np.sin(lat) + np.cos(origin_lat)*np.cos(lat)*np.cos(dl)
    radius = np.hypot(east, north)
    scale = MUN_RADIUS * np.arctan2(radius, dot) / np.where(radius > 1e-14, radius, 1)
    return east * scale, north * scale


def inverse(east, north, origin):
    start, lon = np.radians(origin)
    distance, bearing = np.hypot(east, north) / MUN_RADIUS, np.arctan2(east, north)
    latitude = np.arcsin(np.sin(start)*np.cos(distance) + np.cos(start)*np.sin(distance)*np.cos(bearing))
    longitude = lon + np.arctan2(np.sin(bearing)*np.sin(distance)*np.cos(start),
                                 np.cos(distance)-np.sin(start)*np.sin(latitude))
    return np.degrees(latitude), (np.degrees(longitude) + 180) % 360 - 180


def interpolate(heights, x, y):
    i = np.clip(np.floor(x).astype(int),0,heights.shape[1]-2)
    j = np.clip(np.floor(y).astype(int),0,heights.shape[0]-2)
    u, v = x-i, y-j
    z = ((1-v)*((1-u)*heights[j,i] + u*heights[j,i+1]) +
         v*((1-u)*heights[j+1,i] + u*heights[j+1,i+1]))
    return np.where((u>=0)&(u<=1)&(v>=0)&(v<=1),z,np.nan)


class Terrain:
    def __init__(self, path):
        x, y, lat, lon, alt = np.loadtxt(path, delimiter=",", skiprows=1, unpack=True)
        axis = np.unique(x)
        self.start, self.step = axis[0], axis[1] - axis[0]
        if not np.array_equal(axis, np.unique(y)) or not np.all(np.diff(axis) == self.step):
            raise ValueError("The polar survey requires a regular square projected grid")
        # These are precisely the polar coordinate axes written by JamestownTerrainSurvey.cs.
        r = MUN_RADIUS*np.radians(90 + lat)
        if np.max(np.hypot(x - r*np.cos(np.radians(lon)), y - r*np.sin(np.radians(lon)))) > .02:
            raise ValueError("Survey coordinates do not match the Mun south-polar projection")
        self.heights = np.full((len(axis),len(axis)), np.nan)
        self.heights[np.rint((y-self.start)/self.step).astype(int),
                     np.rint((x-self.start)/self.step).astype(int)] = alt
        self.axis = axis

    def sample(self, latitude, longitude):
        r = MUN_RADIUS*np.radians(90 + latitude)
        x = (r*np.cos(np.radians(longitude)) - self.start) / self.step
        y = (r*np.sin(np.radians(longitude)) - self.start) / self.step
        return interpolate(self.heights,x,y)


class RegionalTerrain:
    def __init__(self, path, origin):
        x,y,z = np.loadtxt(path,delimiter=",",skiprows=1,unpack=True)
        axis = np.unique(x)
        self.origin = origin
        self.start, self.step = axis[0], axis[1]-axis[0]
        if not np.array_equal(axis,np.unique(y)) or not np.all(np.diff(axis)==self.step):
            raise ValueError("The regional survey requires a regular grid")
        self.heights = np.full((len(axis),len(axis)),np.nan)
        self.heights[np.rint((y-self.start)/self.step).astype(int),np.rint((x-self.start)/self.step).astype(int)] = z
        if not np.isfinite(self.heights).all():
            raise ValueError("The regional survey is incomplete")

    def sample(self, latitude, longitude, backdrop=None):
        lat,lon = self.origin
        # The local KSP sampler offsets its latitude and longitude about this grid's own origin.
        e = MUN_RADIUS*np.radians((longitude-lon+180)%360-180)*cos(radians(lat))
        n = MUN_RADIUS*np.radians(latitude-lat)
        i,j = (e-self.start)/self.step,(n-self.start)/self.step
        z = interpolate(self.heights,i,j)
        if backdrop is None:
            return z
        # Reduce the resolution change over one polar-grid cell at the boundary of the fine survey.
        edge = np.minimum.reduce([i,j,self.heights.shape[1]-1-i,self.heights.shape[0]-1-j])
        weight = np.clip(edge*self.step/250,0,1)
        weight = weight*weight*(3-2*weight)
        return np.where(np.isfinite(z),backdrop+weight*(z-backdrop),backdrop)


def measured_sun(path, origin, epoch):
    with path.open(newline="") as src:
        rows = list(csv.DictReader(src))
    near = [r for r in rows if hypot(*project(float(r["lat"]), float(r["lon"]), origin)) < 100 and
            abs(float(r["ut"]) - epoch) < 120]
    if not near:
        raise ValueError("No native skyline observation within 100 m and two minutes of this start")
    row = min(near, key=lambda r: (r["collider"] != "clear", abs(float(r["ut"]) - epoch)))
    return tuple(float(row[k]) for k in ("azimuth", "elevation", "skyline"))


def coordinates(point):
    lat, lon = point
    return f"{abs(lat):.3f}° {'S' if lat < 0 else 'N'}   {abs(lon):.3f}° {'W' if lon < 0 else 'E'}"


def relief(z, step, sun):
    # Average illumination over roughly one native regional sample. Contours use the original heights.
    radius = ceil(2.5*25/step)
    g = np.exp(-.5 * (np.arange(-radius,radius+1)*step/25)**2)
    g /= g.sum()
    def smooth(line):
        return np.convolve(np.pad(line,radius,mode="edge"),g,mode="valid")
    surface = np.apply_along_axis(smooth,0,np.apply_along_axis(smooth,1,z))
    dy, dx = np.gradient(surface, step)
    az, el = map(radians, sun[:2])
    direct = (sin(el)-cos(el)*(dx*sin(az)+dy*cos(az))) / np.sqrt(1+dx*dx+dy*dy)
    lo, hi = np.nanpercentile(z, [2,98])
    rgb = ROCK(np.clip((z-lo)/max(1,hi-lo),0,1))[...,:3]
    # Ambient fill keeps terrain facing away from the low polar Sun legible.
    rgb *= (1 + .68*(np.clip(direct,-.35,.8)-sin(el)))[...,None]
    return np.dstack((np.nan_to_num(np.clip(rgb,0,1)),np.isfinite(z).astype(float)))


def locator(ax, terrain, site, extent):
    # Looking down on the south pole, longitudes increase counterclockwise in these survey axes.
    axis = terrain.axis/1000
    ax.imshow(terrain.heights, extent=(axis[0],axis[-1],axis[0],axis[-1]), origin="lower",
              cmap=ROCK, vmin=4850, vmax=6750, interpolation="bilinear")
    ax.set_facecolor(PAPER)
    for angle in range(0,360,45):
        a = radians(angle)
        ax.plot([0,35*cos(a)],[0,35*sin(a)],color=INK,alpha=.32,lw=.6)
    for lat in (-85,-80):
        radius = MUN_RADIUS*radians(90+lat)/1000
        ax.add_patch(Circle((0,0),radius,fill=False,color=INK,lw=.7,alpha=.7))
        angle = radians(135)
        ax.text(radius*cos(angle),radius*sin(angle),f"{abs(lat)}° S",color=WHITE,ha="center",va="center",
                fontsize=7.4,path_effects=HALO)
    for x,y,label in ((36.4,0,"0°"),(-36.4,0,"180°"),(0,37,"90° E"),(0,-37,"90° W")):
        ax.text(x,y,label,ha="center",va="center",fontsize=7.6,color=INK,
                bbox=dict(facecolor=PAPER,edgecolor="none",pad=1.1))
    ax.plot(0,0,marker="+",color=WHITE,ms=8,mew=1.1)
    ax.text(0,-3.3,"90° S",ha="center",va="top",color=WHITE,fontsize=7.5,path_effects=HALO)
    left,right,bottom,top = extent
    corners = ((left,bottom),(right,bottom),(right,top),(left,top),(left,bottom))
    e,n = np.array(corners).T*1000
    lat,lon = inverse(e,n,site)
    r = MUN_RADIUS*np.radians(90+lat)/1000
    ax.plot(r*np.cos(np.radians(lon)),r*np.sin(np.radians(lon)),color=WHITE,lw=1.0)
    r = MUN_RADIUS*radians(90+site[0])/1000
    ax.scatter(r*cos(radians(site[1])),r*sin(radians(site[1])),c=SITE,marker="D",s=27,edgecolors=INK,lw=.8,zorder=4)
    ax.axis("off")
    ax.set(xlim=(-42,42),ylim=(-40,40),aspect="equal")


def render(terrain, regional, site, site_altitude, crater, rim, sun, out, other=()):
    points = np.array([project(*p,site) for p in (crater,rim)]) / 1000
    floor_pt,rim_pt = points
    radius = np.linalg.norm(floor_pt-rim_pt)
    if radius < terrain.step/1000 or not np.isfinite(terrain.sample(*crater)+terrain.sample(*rim)):
        raise ValueError("The crater floor and rim must be distinct points inside the terrain survey")
    xmin,ymin = np.minimum(floor_pt-radius,0)
    xmax,ymax = np.maximum(floor_pt+radius,0)
    height = max(6,(ymax-ymin)*1.24,(xmax-xmin)*1.22/1.49)
    xmid,ymid = (xmin+xmax)/2,(ymin+ymax)/2
    width = 1.49*height
    extent = (xmid-width/2,xmid+width/2,ymid-height/2,ymid+height/2)
    left,right,bottom,top = extent
    e,n = np.meshgrid(np.linspace(left,right,705),np.linspace(bottom,top,474))
    lat,lon = inverse(e*1000,n*1000,site)
    z = regional.sample(lat,lon,backdrop=terrain.sample(lat,lon))
    if not np.isfinite(z).any():
        raise ValueError("No terrain in the landing chart")
    path = Path(out)
    path.parent.mkdir(parents=True, exist_ok=True)
    with plt.rc_context({"font.family":"DejaVu Sans","axes.unicode_minus":False,"axes.linewidth":.6}):
        fig = plt.figure(figsize=(14,9),facecolor=PAPER)
        fig.text(.055,.923,"Jamestown landing site",color=INK,fontsize=31,weight="bold")
        fig.text(.057,.873,"South polar terrain, Mun",color=SOFT,fontsize=14)
        fig.add_artist(plt.Line2D([.055,.951],[.841,.841],transform=fig.transFigure,color=SOFT,lw=.7))
        ax = fig.add_axes((.073,.176,.605,.640),facecolor="#e1dfd5")
        ax.imshow(relief(z,(right-left)*1000/(e.shape[1]-1),sun),extent=extent,origin="lower",interpolation="bilinear")
        minor = 100 if np.nanmax(z)-np.nanmin(z)<2600 else 200
        levels = np.arange(ceil(np.nanmin(z)/minor)*minor,np.nanmax(z),minor)
        ax.contour(e,n,z,levels=levels,colors=INK,linewidths=.40,alpha=.47)
        major = [v for v in levels if v%(minor*5)==0]
        if major:
            lines = ax.contour(e,n,z,levels=major,colors=INK,linewidths=.80,alpha=.76)
            for label in ax.clabel(lines,fmt=lambda v:f"{v:,.0f}",fontsize=7,inline=True,inline_spacing=3):
                label.set_path_effects([effects.withStroke(linewidth=1.2,foreground="#bcbcaf")])
        for (x,y),label,color,symbol,offset in (
                ((0,0),"Jamestown",SITE,"D",(-10,-13)),(floor_pt,"Near floor",WHITE,"+",(-8,12)),
                (rim_pt,"Near rim",RIM,"o",(-10,10))):
            ax.scatter(x,y,c=color,marker=symbol,s=66,linewidths=1.15,
                       edgecolors=INK if symbol!="+" else None,zorder=6)
            ax.annotate(label,(x,y),xytext=offset,textcoords="offset points",va="center",
                        ha="left" if offset[0]>0 else "right",fontsize=11.2,weight="bold",color=color,
                        path_effects=HALO,zorder=7)
        for label,point,offset in other:
            x,y = np.array(project(*point,site))/1000
            ax.scatter(x,y,c=WHITE,marker="+",s=37,lw=1,zorder=5)
            ax.annotate(label,(x,y),xytext=offset,textcoords="offset points",va="center",ha="left",
                        fontsize=9.7,color=WHITE,path_effects=HALO,zorder=6)
        bar = max(v for v in (.25,.5,1,2,5,10,20,50) if v <= width*.21)
        bx,by = left+.052*width,bottom+.078*height
        ax.plot([bx,bx+bar],[by,by],color=WHITE,lw=3.0,path_effects=HALO,solid_capstyle="butt")
        ax.text(bx+bar/2,by+.026*height,f"{bar:g} km",color=WHITE,fontsize=9.4,ha="center",path_effects=HALO)
        ax.annotate("N",xy=(.949,.935),xytext=(.949,.82),xycoords="axes fraction",
                    ha="center",va="top",fontsize=11,weight="bold",color=WHITE,path_effects=HALO,
                    arrowprops=dict(arrowstyle="-|>",color=WHITE,lw=1.7,path_effects=HALO))
        sx,sy = left+.11*width,top-.13*height
        az = radians(sun[0])
        ax.annotate("",xy=(sx+.074*height*sin(az),sy+.074*height*cos(az)),xytext=(sx,sy),
                    arrowprops=dict(arrowstyle="-|>",color=SITE,lw=1.8,path_effects=HALO))
        ax.text(sx,sy-.018*height,"Sun",color=SITE,weight="bold",ha="center",va="top",fontsize=9,path_effects=HALO)
        ax.set(xlim=(left,right),ylim=(bottom,top),xlabel="East of habitat (km)",ylabel="North of habitat (km)")
        ax.tick_params(colors=SOFT,labelsize=9,length=3)
        for label in (ax.xaxis.label,ax.yaxis.label):
            label.set_color(SOFT)
        fig.text(.718,.790,"South polar cap",size=14,weight="bold",color=INK)
        locator(fig.add_axes((.705,.540,.249,.229)),terrain,site,extent)
        ray = degrees(atan2(rim_pt[0],rim_pt[1]))%360
        fields = (
            ("Habitat",coordinates(site),f"{site_altitude:,.0f} m above Mun datum"),
            ("Rim on course to near floor",f"{np.linalg.norm(rim_pt):.2f} km  ·  {ray:03.0f}° true",
             f"Near floor {float(regional.sample(*crater)):,.0f} m above datum"),
            ("Sun at the Falcon landing",f"{sun[0]:03.0f}° true  ·  {sun[1]:.1f}° elevation",
             f"Terrain skyline {sun[2]:.1f}° in that direction"))
        for j,(title,line,detail) in enumerate(fields):
            yy=.495-j*.130
            fig.text(.718,yy,title,fontsize=11,weight="bold",color=SOFT)
            fig.text(.718,yy-.044,line,fontsize=13.7,color=INK)
            fig.text(.718,yy-.080,detail,fontsize=10,color=SOFT)
        fig.add_artist(plt.Line2D([.055,.951],[.100,.100],transform=fig.transFigure,color=SOFT,lw=.7))
        fig.text(.055,.061,f"KSP 1.12.5   ·   {regional.step:.0f} m regional survey   ·   {terrain.step:.0f} m polar survey   ·   {minor:g} m contours",
                 fontsize=9.3,color=SOFT)
        fig.text(.951,.061,"Distances follow the Mun datum. Bearings use geographic north.",ha="right",fontsize=9.1,color=SOFT)
        fig.savefig(path,dpi=150,facecolor=PAPER,metadata={"Title":"Jamestown landing site"})
        plt.close(fig)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--survey-dir",type=Path,default=SURVEY_DIR)
    parser.add_argument("--output",type=Path,default=Path("docs/models/jamestown-landing-site.png"))
    args = parser.parse_args()
    site = LATITUDE,LONGITUDE
    sun = measured_sun(args.survey_dir/"horizon.csv",site,DAYLIGHT)
    def survey_grid(filename):
        path = args.survey_dir / filename
        return path if path.is_file() else path.with_suffix(".csv.gz")

    region = RegionalTerrain(survey_grid("local-crater.csv"),(-82.77,25.25))
    render(Terrain(survey_grid("polar-grid.csv")),region,site,HABITAT_PAD.ground_asl,
           NEAR_FLOOR,NEAR_RIM,sun,args.output,OTHER_LANDMARKS)
