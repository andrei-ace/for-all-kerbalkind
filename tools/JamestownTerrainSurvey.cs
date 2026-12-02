using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

public sealed partial class CareerOfferSmoke
{
    static readonly CultureInfo SurveyCulture=CultureInfo.InvariantCulture;
    static double SurfaceHeight(CelestialBody body,double lat,double lon) =>
        body.pqsController.GetSurfaceHeight(body.GetRelSurfaceNVector(lat,lon))-body.Radius;

    static string SurveyDir(string folder)
    {
        string path=Path.Combine(KSPUtil.ApplicationRootPath,"saves",folder,"site-survey");
        Directory.CreateDirectory(path);
        return path;
    }

    // Sample a great-circle section toward the Sun. Every point uses its radial
    // altitude on the curved Mun. A ridge on the opposite side of the crater
    // can remain well below the observer's horizontal plane.
    static void Horizon(CelestialBody body, string directory, string name, double lat, double lon, double ut)
    {
        const double rad = Math.PI / 180;
        double a = lat*rad, b = lon*rad;
        var sun = Planetarium.fetch.Sun.position;
        double sa = body.GetLatitude(sun)*rad, db = body.GetLongitude(sun)*rad-b;
        double az = Math.Atan2(Math.Cos(sa)*Math.Sin(db), Math.Cos(a)*Math.Sin(sa)-Math.Sin(a)*Math.Cos(sa)*Math.Cos(db));
        var observer = body.GetWorldSurfacePosition(lat, lon, SurfaceHeight(body,lat,lon)+1.5);
        var radial = (observer-body.position).normalized;
        var solarDirection = (sun-observer).normalized;
        double elevation = Math.Asin(Vector3d.Dot(radial, solarDirection))/rad;
        double observerRadius = (observer-body.position).magnitude;
        double high = -90, far = 0;
        for(int d=10; d<=70000; d+=(d<500 ? 5 : d<5000 ? 25 : 100))
        {
            double arc=d/body.Radius;
            double endLat=Math.Asin(Math.Sin(a)*Math.Cos(arc)+Math.Cos(a)*Math.Sin(arc)*Math.Cos(az));
            double endLon=b+Math.Atan2(Math.Sin(az)*Math.Sin(arc)*Math.Cos(a),Math.Cos(arc)-Math.Sin(a)*Math.Sin(endLat));
            double r=body.Radius+SurfaceHeight(body,endLat/rad,endLon/rad);
            double angle=Math.Atan2(r*Math.Cos(arc)-observerRadius,r*Math.Sin(arc))/rad;
            if(angle>high) { high=angle; far=d; }
        }
        // Check the collider as well when the actual site is in physics range.
        string blocked="unloaded";
        if((FlightGlobals.ActiveVessel.GetWorldPos3D()-observer).magnitude<900)
        {
            var origin = observer+350*radial;
            if(Physics.Raycast((Vector3)origin,(Vector3)(-radial),out RaycastHit ground,700,1<<15,QueryTriggerInteraction.Ignore))
            {
                var eye=ground.point+1.5f*(Vector3)radial;
                bool hit=Physics.Raycast(eye,(Vector3)solarDirection,out RaycastHit ridge,70000,1<<15,QueryTriggerInteraction.Ignore);
                blocked=hit ? ridge.distance.ToString("F1",SurveyCulture) : "clear";
            }
        }
        string path=Path.Combine(directory,"horizon.csv");
        if(!File.Exists(path))File.WriteAllText(path,"site,ut,lat,lon,elevation,azimuth,skyline,ridge_m,collider\n");
        File.AppendAllText(path,string.Format(SurveyCulture,"{0},{1:F1},{2:F6},{3:F6},{4:F3},{5:F3},{6:F3},{7:F0},{8}\n",
            name,ut,lat,lon,elevation,(az/rad+360)%360,high,far,blocked));
    }

    static IEnumerator SurveyJamestown(string folder,string task)
    {
        var body=FlightGlobals.ActiveVessel.mainBody;
        Need(body.bodyName=="Mun","The polar survey needs the Mun");
        string directory=SurveyDir(folder);
        var sun=Planetarium.fetch.Sun.position;
        double ut=Planetarium.GetUniversalTime();
        File.AppendAllText(Path.Combine(directory,"sun.csv"),string.Format(SurveyCulture,"{0:F4},{1:F6},{2:F6}\n",
            ut,body.GetLatitude(sun),body.GetLongitude(sun)));
        if(task=="survey-falcon" || task=="survey-rescue")
        {
            Vessel active=FlightGlobals.ActiveVessel;
            bool survey=task=="survey-falcon";
            Vessel delivery=survey ? FlightGlobals.Vessels.Single(v=>v.vesselName=="Jamestown") : active;
            Vessel local=survey ? active : FlightGlobals.Vessels.Single(v=>v.protoVessel.protoPartSnapshots.Any(p=>p.partName=="famAnnex"));
            string[] requested=File.ReadAllLines(Path.Combine(directory,"sky-sites.csv"))[0].Split(',');
            double lat=survey ? double.Parse(requested[1],SurveyCulture) : local.latitude;
            double lon=survey ? double.Parse(requested[2],SurveyCulture) : local.longitude;
            double range(double a,double b) => body.Radius*Vector3d.Angle(body.GetRelSurfaceNVector(a,b),
                body.GetRelSurfaceNVector(lat,lon))*Math.PI/180;
            double rangeAt(double t)
            {
                var position=delivery.orbit.getPositionAtUT(ut+t);
                return range(body.GetLatitude(position),body.GetLongitude(position)-360*t/body.rotationPeriod);
            }
            double minimum=double.PositiveInfinity, when=0;
            for(double t=0;t<delivery.orbit.period;t+=1)
            {
                double d=rangeAt(t);
                if(d<minimum){minimum=d;when=t;}
            }
            double nearest=when;
            for(double t=Math.Max(0,nearest-1);t<nearest+1;t+=.01)
            {
                double d=rangeAt(t);
                if(d<minimum){minimum=d;when=t;}
            }
            Need(local.Landed && delivery.orbit.inclination>89.9 && active.GetVesselCrew().Count==2,"Unexpected scenario crew or surface/orbit geometry");
            if(survey)
            {
                Need(range(local.latitude,local.longitude)>80 && range(local.latitude,local.longitude)<130,
                    "Falcon must leave the habitat pad clear");
                Need(active.FindPartModulesImplementing<ModuleScienceExperiment>().Any(m=>m.experimentID=="FAMPolarCore" ||
                    m.experimentID.IndexOf("core",StringComparison.OrdinalIgnoreCase)>=0),"Missing polar core sampler on Falcon");
            }
            string path=Path.Combine(directory,"approaches.csv");
            if(!File.Exists(path))File.WriteAllText(path,"task,ut,ship,cross_track_m,delay_s,initial_ground_separation_m\n");
            File.AppendAllText(path,string.Format(SurveyCulture,"{0},{1:F1},{2},{3:F2},{4:F2},{5:F2}\n",
                task,ut,delivery.vesselName,minimum,when,range(local.latitude,local.longitude)));
            Need(minimum<900,"Packaged polar pass misses the field by "+minimum+" m");
            yield break;
        }
        if(task=="survey-level")
        {
            var home=FlightGlobals.ActiveVessel;
            var hull=home.parts.Single(p=>p.partInfo.name=="famJamestown");
            double until=Planetarium.GetUniversalTime()+32, peak=0;
            while(Planetarium.GetUniversalTime()<until)
            {
                if(Planetarium.GetUniversalTime()>until-30)
                {
                    Need(home.Landed && hull.vessel==home,"Habitat left the surface");
                    peak=Math.Max(peak,Vector3d.Angle(hull.transform.up,home.GetWorldPos3D()-body.position));
                }
                yield return new WaitForFixedUpdate();
            }
            double finalTilt=Vector3d.Angle(hull.transform.up,home.GetWorldPos3D()-body.position);
            string path=Path.Combine(directory,"settled.csv");
            if(!File.Exists(path))File.WriteAllText(path,"ut,latitude,longitude,tilt,peak30s,speed,parts\n");
            File.AppendAllText(path,string.Format(SurveyCulture,"{0:F1},{1:F7},{2:F7},{3:F4},{4:F4},{5:F5},{6}\n",
                Planetarium.GetUniversalTime(),home.latitude,home.longitude,finalTilt,peak,home.srfSpeed,home.parts.Count));
            Need(finalTilt<.75 && home.srfSpeed<.1,"Habitat is not settled and horizontal");
            yield break;
        }
        if(task=="survey-sun")yield break;
        if(task=="survey-pole")
        {
            const int step=250,extent=35000;
            using(var file=new StreamWriter(Path.Combine(directory,"polar-grid.csv")))
            {
                file.WriteLine("x_m,y_m,lat,lon,height_m");
                for(int y=-extent;y<=extent;y+=step)
                {
                    for(int x=-extent;x<=extent;x+=step)
                    {
                        double radius=Math.Sqrt(x*(double)x+y*(double)y);
                        if(radius>extent) continue;
                        double lat=-90+radius/body.Radius*180/Math.PI,lon=Math.Atan2(y,x)*180/Math.PI;
                        file.WriteLine(string.Format(SurveyCulture,"{0},{1},{2:F7},{3:F7},{4:F3}",
                            x,y,lat,lon,SurfaceHeight(body,lat,lon)));
                    }
                    if(y%1000==0) yield return null;
                }
            }
            yield break;
        }
        bool physical=task=="survey-ground";
        string[] batches=File.ReadAllLines(Path.Combine(directory,physical?"ground-sites.csv":task=="survey-horizon"?"sky-sites.csv":"candidates.csv"));
        foreach(string line in batches)
        {
            if(string.IsNullOrWhiteSpace(line) || line.StartsWith("#"))continue;
            string[] item=line.Split(',');
            string name=item[0];
            Need(System.Text.RegularExpressions.Regex.IsMatch(name,@"\A[a-z0-9-]+\z"),"Invalid survey site name");
            double latitude=double.Parse(item[1],SurveyCulture),longitude=double.Parse(item[2],SurveyCulture);
            if(task=="survey-horizon")
            {
                Horizon(body,directory,name,latitude,longitude,ut);
                yield return null;
                continue;
            }
            int extent=int.Parse(item[3],SurveyCulture),step=int.Parse(item[4],SurveyCulture);
            double scale=double.Parse(item[5],SurveyCulture);
            double rad=Math.PI/180,unit=1/(body.Radius*rad);
            using(var file=new StreamWriter(Path.Combine(directory,(physical?"ground-":"local-")+name+".csv")))
            {
                file.WriteLine("east,north,asl");
                for(int n=-extent;n<=extent;n+=step)
                {
                    for(int e=-extent;e<=extent;e+=step)
                    {
                        double lat=latitude+n*unit,lon=longitude+e*unit/Math.Cos(latitude*rad);
                        double height=SurfaceHeight(body,lat,lon);
                        if(physical)
                        {
                            var up=(Vector3)(body.GetWorldSurfacePosition(lat,lon,height)-body.position).normalized;
                            var origin=body.GetWorldSurfacePosition(lat,lon,height+scale);
                            Need(Physics.Raycast((Vector3)origin,-up,out RaycastHit ground,(float)(2*scale),1<<15,QueryTriggerInteraction.Ignore),
                                $"Local terrain is unloaded at {name} {e}/{n}");
                            height=body.GetAltitude(ground.point);
                        }
                        file.WriteLine(string.Format(SurveyCulture,"{0},{1},{2:F4}",e,n,height));
                    }
                    if(n%Math.Max(step,step*8)==0)yield return null;
                }
            }
        }
    }
}
