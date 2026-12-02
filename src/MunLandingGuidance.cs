using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using KSP.UI.Screens;
using UnityEngine;

namespace FAMSeasons
{
    public sealed class FAMLandingRadar : PartModule
    {
        [KSPEvent(guiActive=true, guiName="Open Mun landing radar")]
        public void OpenRadar()
        {
            if (vessel != FlightGlobals.ActiveVessel) return;
            if (vessel.mainBody?.flightGlobalsIndex != 2)
            {
                ScreenMessages.PostScreenMessage("LR-2 standby — Mun acquisition begins inside the Mun's sphere of influence.", 3f);
                return;
            }
            MunLandingGuidance.InFlight?.ShowInstrument(this);
        }
    }

    // Surface navigation uses the actual body, terrain and vessels in the current flight.
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public sealed class MunLandingGuidance : MonoBehaviour
    {
        private const double Deg = Math.PI / 180, StandOff = 65;
        private Vessel ship, target;
        internal static MunLandingGuidance InFlight { get; private set; }
        private FAMLandingRadar instrument;
        private readonly List<Vessel> beacons = new List<Vessel>();
        private bool expanded, hidden, safeSite, impactVisible;
        private Rect window;
        private double latitude, longitude, distance, bearing, height, gravity, acceleration, brakeHeight;
        private double markerLatitude,markerLongitude;
        private float nextReading, nextHardwareScan;
        private string prediction = "";
        private double impactLatitude, impactLongitude, scale, mapLatitude, mapLongitude, mapScale;
        private Texture2D terrain;
        private Coroutine mapScan;
        private int mapDetail;
        private Vector3d up;
        private ApplicationLauncherButton button;
        private int rangeMode;
        private static readonly double[] Ranges = {100,250,500,1000,3000,10000,30000};
        private static readonly Color Phosphor=new Color(.48f,.87f,.57f);
        private static readonly Color Amber=new Color(.99f,.72f,.31f);
        private static readonly Color Ice=new Color(.75f,.9f,.89f);
        private GUIStyle dialLabel, face, caption, digits, switchFace;
        private static readonly Color Panel=new Color(.111f,.126f,.136f,.985f), Metal=new Color(.26f,.29f,.30f),
            Glass=new Color(.055f,.079f,.07f), Enamel=new Color(.80f,.82f,.78f), Muted=new Color(.61f,.67f,.64f);
        private const int PanelWidth=416, PanelHeight=452;

        private void Awake()
        {
            InFlight=this;
            GameEvents.onHideUI.Add(Hide);
            GameEvents.onShowUI.Add(Show);
        }

        private void OnDestroy()
        {
            if (InFlight==this) InFlight=null;
            if (terrain!=null) Destroy(terrain);
            RemoveButton();
            GameEvents.onHideUI.Remove(Hide);
            GameEvents.onShowUI.Remove(Show);
        }

        private void Hide() { hidden = true; }
        private void Show() { hidden = false; }

        private static double Clamp(double v, double a, double b) => Math.Max(a,Math.Min(b,v));
        private static double Wrap(double degrees) => (degrees + 540) % 360 - 180;
        private static double Ground(CelestialBody body, double lat, double lon) =>
            body.pqsController.GetSurfaceHeight(body.GetRelSurfaceNVector(lat,lon)) - body.Radius;
        private static double Arc(CelestialBody body, double lat1, double lon1, double lat2, double lon2)
        {
            double a = Math.Pow(Math.Sin((lat2-lat1)*Deg/2),2) +
                Math.Cos(lat1*Deg)*Math.Cos(lat2*Deg)*Math.Pow(Math.Sin((lon2-lon1)*Deg/2),2);
            return 2*body.Radius*Math.Asin(Math.Sqrt(Clamp(a,0,1)));
        }

        private static bool Has(Vessel v, string name) => v.loaded
            ? v.parts.Any(p => p.partInfo?.name == name)
            : v.protoVessel?.protoPartSnapshots.Any(p => p.partName == name) == true;

        private int siteDetail;
        private bool terrainLock;
        private float nextTerrainCheck;

        // Great-circle offsets keep the four feet correctly spaced even at a pole.
        private static void OffsetSite(CelestialBody body, double lat, double lon, double north, double east,
                                       out double outLat, out double outLon)
        {
            double arc=Math.Sqrt(north*north+east*east)/body.Radius, course=Math.Atan2(east,north), phi=lat*Deg;
            double sine=Math.Sin(phi)*Math.Cos(arc)+Math.Cos(phi)*Math.Sin(arc)*Math.Cos(course);
            outLat=Math.Asin(Clamp(sine,-1,1))/Deg;
            outLon=Wrap(lon+Math.Atan2(Math.Sin(course)*Math.Sin(arc)*Math.Cos(phi),
                                       Math.Cos(arc)-Math.Sin(phi)*sine)/Deg);
        }

        private static bool TerrainHit(CelestialBody body, double lat, double lon, out double altitude, out double slope)
        {
            altitude=Ground(body,lat,lon); slope=0;
            var position=body.GetWorldSurfacePosition(lat,lon,altitude+140);
            var up=(position-body.position).normalized;
            RaycastHit hit;
            if (!Physics.Raycast((Vector3)position,-(Vector3)up,out hit,300,1<<15)) return false;
            altitude=body.GetAltitude(hit.point);
            slope=Vector3.Angle(hit.normal,(Vector3)up);
            return true;
        }

        private List<Vector2> Footprint(out double radius)
        {
            var points=new List<Vector2>();
            var reference=ship.ReferenceTransform;
            var wheels=ship.FindPartModulesImplementing<ModuleWheelBase>();
            foreach (var wheel in wheels)
            {
                Vector3 center=wheel.Wheel!=null && wheel.Wheel.isActiveAndEnabled
                    ? wheel.Wheel.WheelCenter : wheel.part.transform.position;
                var local=reference.InverseTransformDirection(center-(Vector3)ship.CoM);
                points.Add(new Vector2(local.z,local.x));
            }
            double outer=points.Count==0 ? 1.2 : points.Max(p=>p.magnitude);
            if (points.Count==0)
                foreach (var part in ship.parts)
                {
                    var local=reference.InverseTransformDirection(part.transform.position-(Vector3)ship.CoM);
                    float extent=part.collider!=null ? Mathf.Min(4,part.collider.bounds.extents.magnitude) : .5f;
                    outer=Math.Max(outer,new Vector2(local.z,local.x).magnitude+extent);
                }
            radius=Clamp(outer+.8,2,22);
            // Keep a margin around all feet whatever the final yaw or suspension travel.
            for (int i=0;i<12;i++)
                points.Add(new Vector2((float)(radius*Math.Cos(i*Math.PI/6)),(float)(radius*Math.Sin(i*Math.PI/6))));
            return points;
        }

        private double SiteSlope(double lat,double lon,List<Vector2> footprint,bool physical)
        {
            var body=ship.mainBody;
            double center, normal=0;
            if (physical) { if (!TerrainHit(body,lat,lon,out center,out normal)) return 100; }
            else center=Ground(body,lat,lon);
            foreach (var pt in footprint)
            {
                double y,x,altitude,slope=0;
                OffsetSite(body,lat,lon,pt.x,pt.y,out y,out x);
                if (physical) { if (!TerrainHit(body,y,x,out altitude,out slope)) return 100; }
                else altitude=Ground(body,y,x);
                double gradient=Math.Atan2(Math.Abs(altitude-center),Math.Max(.15,pt.magnitude))/Deg;
                normal=Math.Max(normal,Math.Max(gradient,slope));
            }
            return normal;
        }

        private int TargetDetail(double lat,double lon)
        {
            double range=Arc(ship.mainBody,ship.latitude,ship.longitude,lat,lon);
            return range<1200 && ship.radarAltitude<700 ? 2 : range<2700 && ship.radarAltitude<2200 ? 1 : 0;
        }

        private void Select(Vessel beacon)
        {
            target=beacon;
            var body=ship.mainBody;
            if(beacon==null) {
                var plan=FindObjectOfType<FAMScenarioObjectives>()?.SavedJamestownSite;
                if(plan!=null) { markerLatitude=plan.SiteLatitude; markerLongitude=plan.SiteLongitude; }
                else if(!SeasonTwoFlightLog.SavedSurveyMarker(out markerLatitude,out markerLongitude)) {
                    markerLatitude=JamestownSite.Current.MarkerLatitude;markerLongitude=JamestownSite.Current.MarkerLongitude;
                }
            }
            double lat=beacon?.latitude ?? markerLatitude,lon=beacon?.longitude ?? markerLongitude;
            double radius,altitude,slope;
            var footprint=Footprint(out radius);
            siteDetail=TargetDetail(lat,lon);
            terrainLock=siteDetail>0 && TerrainHit(body,lat,lon,out altitude,out slope);
            nextTerrainCheck=Time.unscaledTime+3;
            var obstacles=FlightGlobals.Vessels.Where(v=>v!=null && v!=ship && v.Landed && v.mainBody==body).ToArray();
            double best=double.PositiveInfinity;
            safeSite=false;
            // First try the standard 65 m separation. Expand a little if every footprint is steep or occupied.
            foreach (double offset in beacon==null ? new[]{0d} : new[]{StandOff,50d,80d,100d})
            {
                int candidates=offset==0 ? 1 : 24;
                for (int i=0;i<candidates;i++)
                {
                    double az=i*2*Math.PI/candidates,y,x;
                    OffsetSite(body,lat,lon,offset*Math.Cos(az),offset*Math.Sin(az),out y,out x);
                    bool occupied=obstacles.Any(v=>Arc(body,y,x,v.latitude,v.longitude)<Math.Max(24,radius+10));
                    double grade=SiteSlope(y,x,footprint,terrainLock);
                    double score=grade + Math.Abs(offset-StandOff)*.022 + (occupied ? 120 : 0);
                    if (score>=best) continue;
                    best=score; latitude=y; longitude=x; safeSite=!occupied && grade<7;
                }
                if (safeSite) break;
            }
            nextReading=0;
        }

        private void Acquire()
        {
            beacons.Clear();
            beacons.AddRange(FlightGlobals.Vessels.Where(v => v!=null && v!=ship && v.Landed &&
                v.mainBody==ship.mainBody && (Has(v,"famJamestown") || Has(v,"famAnnex")))
                .OrderBy(v => (Has(ship,"famLSAMCab") || Has(ship,"famLSAMRescueCab")) == Has(v,"famAnnex") ? 0 : 1)
                .ThenBy(v => Arc(ship.mainBody,ship.latitude,ship.longitude,v.latitude,v.longitude)));
            var selected = FlightGlobals.fetch.VesselTarget?.GetVessel();
            if (selected!=null && selected!=ship && selected.Landed && selected.mainBody==ship.mainBody &&
                !beacons.Contains(selected)) beacons.Insert(0,selected);
            Select(beacons.Contains(selected) ? selected : beacons.FirstOrDefault());
        }

        private void Update()
        {
            var current = FlightGlobals.ActiveVessel;
            if (current!=ship)
            {
                button?.SetFalse(false); ship=current; target=null; instrument=null; expanded=false; nextHardwareScan=0;
            }
            if (ship!=null && Time.unscaledTime >= nextHardwareScan &&
                (instrument==null || instrument.vessel!=ship || !instrument.isEnabled))
            {
                instrument=ship.FindPartModulesImplementing<FAMLandingRadar>().FirstOrDefault(m=>m.isEnabled);
                nextHardwareScan=Time.unscaledTime+.4f;
            }
            if (!Eligible) { Close(); RemoveButton(); return; }
            if (button==null && ApplicationLauncher.Ready) {
                var icon=GameDatabase.Instance.GetTexture("FAMSeasons/Season2/UI/LandingRadar",false);
                button=ApplicationLauncher.Instance.AddModApplication(Open,Close,null,null,null,null,
                    ApplicationLauncher.AppScenes.FLIGHT | ApplicationLauncher.AppScenes.MAPVIEW,icon);
            }
            if (expanded && Time.unscaledTime>=nextReading)
            {
                nextReading=Time.unscaledTime+.7f;
                if (target!=null && (!target.Landed || target.mainBody!=ship.mainBody)) Acquire();
                Read();
                prediction=Forecast();
                UpdateTerrain();
            }
        }

        private bool Eligible => FlightGlobals.ready && ship!=null && ship.mainBody!=null &&
            ship.mainBody.flightGlobalsIndex==2 && !ship.isEVA && ship.vesselType!=VesselType.Debris &&
            instrument!=null && instrument.vessel==ship;

        internal void ShowInstrument(FAMLandingRadar head)
        {
            if (head==null || head.vessel!=FlightGlobals.ActiveVessel) return;
            ship=head.vessel; instrument=head;
            if (Eligible) { button?.SetTrue(false); Open(); }
        }

        private void FixedUpdate()
        {
            if (!expanded || !Eligible || ship.packed) return;
            double demand=.12*TimeWarp.fixedDeltaTime;
            if (instrument.part.RequestResource("ElectricCharge",demand) >= .99*demand) return;
            button?.SetFalse(false); Close();
            ScreenMessages.PostScreenMessage("LR-2 landing radar lost electrical power.",3f);
        }

        private void Read()
        {
            var body=ship.mainBody;
            up=(ship.CoM-body.position).normalized;
            double anchorLat=target?.latitude ?? markerLatitude,anchorLon=target?.longitude ?? markerLongitude;
            int detail=TargetDetail(anchorLat,anchorLon);
            // Recheck nearby collision triangles as KSP increases terrain detail during approach.
            // Freeze an acquired fix in the final 100 m so the crosshair stays steady for touchdown.
            if ((detail>siteDetail || detail>0 && !terrainLock && Time.unscaledTime>=nextTerrainCheck) &&
                (ship.radarAltitude>100 || !terrainLock)) Select(target);
            distance=Arc(body,ship.latitude,ship.longitude,latitude,longitude);
            double phi=ship.latitude*Deg, goal=latitude*Deg, dl=Wrap(longitude-ship.longitude)*Deg;
            bearing=(Math.Atan2(Math.Sin(dl)*Math.Cos(goal),Math.Cos(phi)*Math.Sin(goal)-
                Math.Sin(phi)*Math.Cos(goal)*Math.Cos(dl))/Deg+360)%360;
            height=Math.Max(0,ship.radarAltitude);
            gravity=body.gravParameter/(ship.CoM-body.position).sqrMagnitude;
            double thrust=ship.FindPartModulesImplementing<ModuleEngines>().Where(e => e.EngineIgnited &&
                !e.flameout && e.isEnabled).Sum(e => e.maxThrust*e.thrustPercentage*.01);
            acceleration=thrust/Math.Max(.001,ship.GetTotalMass());
            double down=Math.Max(0,-ship.verticalSpeed);
            brakeHeight=acceleration>gravity ? down*down/(2*(acceleration-gravity))+down*2 : double.PositiveInfinity;
        }

        private double TerrainClearance(double ut, double elapsed, out double lat, out double lon)
        {
            var body=ship.mainBody;
            var relative=ship.orbit.getRelativePositionAtUT(ut+elapsed).xzy;
            var position=body.position+relative;
            lat=body.GetLatitude(position);
            lon=Wrap(body.GetLongitude(position)-360*elapsed/body.rotationPeriod);
            return relative.magnitude-body.Radius-Ground(body,lat,lon);
        }

        private string Forecast()
        {
            impactVisible=false;
            if (ship.LandedOrSplashed) return "Surface contact";
            var orbit=ship.orbit;
            if (orbit==null) return "";
            // The conic is re-sampled after every burn. Mun rotation advances during the coast.
            double ut=Planetarium.GetUniversalTime(), horizon=Math.Min(3600,orbit.period);
            if (double.IsNaN(horizon) || horizon<=0) horizon=1800;
            double dt=Clamp(height / Math.Max(10,ship.srfSpeed) / 3,1,15), lower=0;
            for (double t=dt; t<=horizon; t+=dt)
            {
                double lat,lon;
                if (TerrainClearance(ut,t,out lat,out lon)<=0)
                {
                    double upper=t;
                    for (int i=0; i<10; i++)
                    {
                        double mid=(lower+upper)/2;
                        if (TerrainClearance(ut,mid,out lat,out lon)>0) lower=mid; else upper=mid;
                    }
                    TerrainClearance(ut,upper,out lat,out lon);
                    impactVisible=true; impactLatitude=lat; impactLongitude=lon;
                    return $"T–{upper:0} s    Miss {Arc(ship.mainBody,lat,lon,latitude,longitude):N0} m";
                }
                lower=t;
            }
            return "No terrain crossing on this pass";
        }

        private void Open() { if (Eligible) { expanded=true; Acquire(); Read(); UpdateTerrain(); } }
        private void Close() { expanded=false; }
        private void RemoveButton()
        {
            if (button!=null && ApplicationLauncher.Instance!=null)
                ApplicationLauncher.Instance.RemoveModApplication(button);
            button=null;
        }

        private Vector2 Offset(double lat, double lon)
        {
            double phi=ship.latitude*Deg, goal=lat*Deg, dl=Wrap(lon-ship.longitude)*Deg;
            double course=Math.Atan2(Math.Sin(dl)*Math.Cos(goal),Math.Cos(phi)*Math.Sin(goal)-
                Math.Sin(phi)*Math.Cos(goal)*Math.Cos(dl));
            double metres=Arc(ship.mainBody,ship.latitude,ship.longitude,lat,lon);
            return new Vector2((float)(metres*Math.Sin(course)),(float)(metres*Math.Cos(course)));
        }

        private void UpdateTerrain()
        {
            var body=ship.mainBody;
            double request=Math.Max(100,Math.Max(distance*1.18,ship.horizontalSrfSpeed*10));
            scale=rangeMode>0 ? Ranges[rangeMode-1] : Ranges.FirstOrDefault(r=>r>=request);
            if (scale==0) scale=Ranges[Ranges.Length-1];
            int detail=scale>1000 || ship.radarAltitude>2200 ? 0 : ship.radarAltitude>700 ? 1 : 2;
            double altitude,slope;
            if (detail>0 && !TerrainHit(body,ship.latitude,ship.longitude,out altitude,out slope)) detail=0;
            if (terrain!=null && mapScale==scale && mapDetail==detail &&
                Arc(body,mapLatitude,mapLongitude,ship.latitude,ship.longitude)<scale/22) return;
            mapLatitude=ship.latitude; mapLongitude=ship.longitude; mapScale=scale; mapDetail=detail;
            if (terrain==null)
            {
                terrain=new Texture2D(41,41,TextureFormat.RGBA32,false);
                terrain.filterMode=FilterMode.Bilinear;
                terrain.SetPixels(Enumerable.Repeat(Glass,41*41).ToArray()); terrain.Apply(false);
            }
            if (mapScan!=null) StopCoroutine(mapScan);
            mapScan=StartCoroutine(ScanTerrainMap(body,mapLatitude,mapLongitude,scale,detail>0));
        }

        private IEnumerator ScanTerrainMap(CelestialBody body,double lat,double lon,double range,bool physical)
        {
            // Ground returns arrive by rows. Cap expensive physics queries at 12 per rendered frame.
            // Each close-range sweep covers 81 points; the foot survey uses its independent finer footprint.
            int n=physical ? 9 : 17, perFrame=physical ? 12 : 64;
            var samples=new double[n,n];
            double spacing=2*range/(n-1);
            for (int i=0;i<n*n;i++)
            {
                if (i>0 && i%perFrame==0) yield return null;
                int x=i%n,y=i/n;
                double phi,lambda,elevation,normal;
                OffsetSite(body,lat,lon,(y-n/2)*spacing,(x-n/2)*spacing,out phi,out lambda);
                if (physical) TerrainHit(body,phi,lambda,out elevation,out normal);
                else elevation=Ground(body,phi,lambda);
                samples[x,y]=elevation;
            }
            // Bilinear heights preserve the colour and contour scale at every zoom setting.
            const int size=41;
            var heights=new double[size,size];
            for (int y=0;y<size;y++)
                for (int x=0;x<size;x++)
                {
                    double sx=x*(n-1d)/(size-1),sy=y*(n-1d)/(size-1);
                    int ix=Math.Min(n-2,(int)sx),iy=Math.Min(n-2,(int)sy);
                    double dx=sx-ix,dy=sy-iy;
                    heights[x,y]=(1-dy)*((1-dx)*samples[ix,iy]+dx*samples[ix+1,iy])+
                                      dy*((1-dx)*samples[ix,iy+1]+dx*samples[ix+1,iy+1]);
                }
            var pixels=new Color32[size*size];
            double step=2*range/(size-1);
            for (int y=0;y<size;y++)
                for (int x=0;x<size;x++)
                {
                    int west=Math.Max(0,x-1),east=Math.Min(size-1,x+1),south=Math.Max(0,y-1),north=Math.Min(size-1,y+1);
                    double dx=(heights[east,y]-heights[west,y])/((east-west)*step);
                    double dy=(heights[x,north]-heights[x,south])/((north-south)*step);
                    double grade=Math.Sqrt(dx*dx+dy*dy);
                    double shade=Clamp(.34+1.4*(dy-dx)+.18*(heights[x,y]-heights[size/2,size/2])/range,.05,1);
                    pixels[y*size+x]=Color.Lerp(new Color(.055f,.086f,.068f),grade>.26 ? new Color(.63f,.43f,.18f) :
                        new Color(.27f,.53f,.32f),(float)shade);
                }
            terrain.SetPixels32(pixels); terrain.Apply(false);
            mapScan=null;
        }

        private static void Line(Vector2 a, Vector2 b, Color color, float width=1)
        {
            var previous=GUI.matrix;var ink=GUI.color;
            GUI.color=color;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(b.y-a.y,b.x-a.x)*Mathf.Rad2Deg,a);
            GUI.DrawTexture(new Rect(a.x,a.y-width*.5f,(b-a).magnitude,width),Texture2D.whiteTexture);
            GUI.matrix=previous;GUI.color=ink;
        }

        private void Letter(Vector2 p,string label,Color ink)
        {
            if (dialLabel==null) dialLabel=new GUIStyle(GUI.skin.label){fontSize=11,fontStyle=FontStyle.Bold,alignment=TextAnchor.MiddleCenter};
            dialLabel.normal.textColor=ink;
            GUI.Label(new Rect(p.x-16,p.y-9,32,18),label,dialLabel);
        }

        private static void Mark(Vector2 p,int symbol,Color color)
        {
            const float r=4.5f;
            if (symbol==2) {
                Line(p+new Vector2(-r,-r),p+new Vector2(r,r),color,2);
                Line(p+new Vector2(r,-r),p+new Vector2(-r,r),color,2);
                return;
            }
            for(int i=0;i<4;i++) {
                float a=(i+(symbol==0?0:.5f))*Mathf.PI/2,b=a+Mathf.PI/2;
                Line(p+new Vector2(Mathf.Sin(a),Mathf.Cos(a))*6,p+new Vector2(Mathf.Sin(b),Mathf.Cos(b))*6,color,2);
            }
        }

        private void Plot(Rect area)
        {
            if (Event.current.type!=EventType.Repaint || terrain==null) return;
            var dial=new Rect(area.center.x-98,area.center.y-98,196,196);
            GUI.DrawTexture(dial,terrain);
            var center=dial.center;
            var grid=new Color(.42f,.64f,.46f,.49f);
            for(int band=1;band<=2;band++) {
                var last=new Vector2(center.x,center.y-45*band);
                for(int i=1;i<=48;i++) {
                    float a=i*Mathf.PI/24;
                    var next=center+new Vector2(Mathf.Sin(a),-Mathf.Cos(a))*45*band;
                    Line(last,next,grid);last=next;
                }
            }
            Line(center+Vector2.left*92,center+Vector2.right*92,grid);
            Line(center+Vector2.up*92,center+Vector2.down*92,grid);
            Letter(center+new Vector2(0,-86),"N",Ice);Letter(center+new Vector2(86,0),"E",Ice);
            Letter(center+new Vector2(0,86),"S",Ice);Letter(center+new Vector2(-86,0),"W",Ice);
            Func<Vector2,Vector2> plot=offset=> {
                var v=Vector2.ClampMagnitude(offset*(90/(float)scale),90);
                return center+new Vector2(v.x,-v.y);
            };
            if (target!=null) Mark(plot(Offset(target.latitude,target.longitude)),1,Amber);
            Mark(plot(Offset(latitude,longitude)),0,Phosphor);
            if (impactVisible) Mark(plot(Offset(impactLatitude,impactLongitude)),2,new Color(1f,.49f,.34f));
            var north=(ship.mainBody.GetSurfaceNVector(Math.Min(89.99999,ship.latitude+.0001),ship.longitude)-up).normalized;
            north=Vector3d.Exclude(up,north).normalized;
            var east=(ship.mainBody.GetSurfaceNVector(ship.latitude,ship.longitude+.001)-up).normalized;
            east=Vector3d.Exclude(up,east).normalized;
            var drift=plot(new Vector2((float)Vector3d.Dot(ship.srf_velocity,east),(float)Vector3d.Dot(ship.srf_velocity,north))*10);
            Line(center,drift,Ice,2);
            if ((drift-center).magnitude>8) {
                var along=(drift-center).normalized;
                var tip=new Vector2(-along.y,along.x)*3;
                Line(drift,drift-6*along+tip,Ice,2);Line(drift,drift-6*along-tip,Ice,2);
            }
            Line(center+Vector2.left*5,center+Vector2.right*5,Color.white,2);
            Line(center+Vector2.up*5,center+Vector2.down*5,Color.white,2);
        }

        private void OnGUI()
        {
            if (hidden || !Eligible || !expanded) return;
            var skin=GUI.skin;
            GUI.skin=HighLogic.Skin;
            if (window.width==0) window=new Rect(14,Math.Max(30,Screen.height*.13f),PanelWidth,PanelHeight);
            window.x=Mathf.Clamp(window.x,0,Math.Max(0,Screen.width-window.width));
            window.y=Mathf.Clamp(window.y,0,Math.Max(0,Screen.height-window.height));
            window=GUI.Window(GetInstanceID(),window,Draw,"Mun Landing Radar");
            GUI.skin=skin;
        }

        private static void Fill(Rect rect, Color color)
        {
            var old=GUI.color; GUI.color=color; GUI.DrawTexture(rect,Texture2D.whiteTexture); GUI.color=old;
        }

        private static void ReadLabel(Rect box,string text,GUIStyle style,Color ink,TextAnchor anchor)
        {
            style.alignment=anchor;
            style.normal.textColor=ink;
            GUI.Label(box,text,style);
        }

        private void Styles()
        {
            if (face!=null) return;
            face=new GUIStyle(GUI.skin.label){fontSize=13,wordWrap=false,clipping=TextClipping.Clip,padding=new RectOffset()};
            caption=new GUIStyle(face){fontSize=11,fontStyle=FontStyle.Bold};
            digits=new GUIStyle(face){fontSize=16,fontStyle=FontStyle.Bold};
            switchFace=new GUIStyle(GUI.skin.button){fontSize=12,alignment=TextAnchor.MiddleCenter,padding=new RectOffset(2,2,0,0)};
        }

        private void ScaleTape(Rect rect,double value,double interval,string label,string unit)
        {
            Fill(rect,Glass);
            int baseTick=(int)Math.Floor(value/interval);
            for(int i=baseTick-4;i<=baseTick+4;i++) {
                float y=rect.center.y+(float)((value/interval-i)*18);
                if (y<rect.y+11 || y>rect.yMax-11 || label=="ALT" && i<0) continue;
                float start=i%2==0?10:5;
                Line(new Vector2(rect.xMax-start,y),new Vector2(rect.xMax-1,y),Muted);
                if (i%2==0) ReadLabel(new Rect(rect.x+2,y-8,rect.width-15,16),(i*interval).ToString("0"),face,Muted,TextAnchor.MiddleRight);
            }
            Fill(new Rect(rect.x,rect.center.y-11,rect.width,22),new Color(.12f,.17f,.14f));
            ReadLabel(new Rect(rect.x+1,rect.center.y-11,rect.width-8,22),value.ToString(label=="ALT"?"0":"+0.0;-0.0;0.0"),digits,Phosphor,TextAnchor.MiddleRight);
            Line(new Vector2(rect.xMax-1,rect.center.y),new Vector2(rect.xMax-5,rect.center.y-3),Amber,2);
            Line(new Vector2(rect.xMax-1,rect.center.y),new Vector2(rect.xMax-5,rect.center.y+3),Amber,2);
            ReadLabel(new Rect(rect.x,rect.y-19,rect.width,17),label,caption,Enamel,TextAnchor.MiddleCenter);
            ReadLabel(new Rect(rect.x,rect.yMax+1,rect.width,16),unit,caption,Muted,TextAnchor.MiddleCenter);
        }

        private void Reading(int col,int row,string label,string value,string unit)
        {
            float x=col==0?14:212,y=273+row*21;
            ReadLabel(new Rect(x,y,82,20),label,caption,Muted,TextAnchor.MiddleLeft);
            ReadLabel(new Rect(x+82,y,78,20),value,digits,Enamel,TextAnchor.MiddleRight);
            ReadLabel(new Rect(x+164,y,25,20),unit,caption,Muted,TextAnchor.MiddleLeft);
        }

        private void Draw(int id)
        {
            Styles();
            const int x=12;
            Fill(new Rect(5,23,406,423),Panel);
            Fill(new Rect(x,29,392,1),Metal);
            string name=target==null?"Shackleton survey shelf":target.vesselName.Replace("FAM S2 - ","");
            ReadLabel(new Rect(14,33,230,20),name,face,Enamel,TextAnchor.MiddleLeft);
            string beaconLabel=target==null ? "SURVEY POINT" : "BEACON   /   "+
                Arc(ship.mainBody,latitude,longitude,target.latitude,target.longitude).ToString("0")+" m OFFSET";
            ReadLabel(new Rect(247,33,154,20),beaconLabel,caption,Amber,TextAnchor.MiddleRight);
            Fill(new Rect(x,58,213,208),Metal);
            Fill(new Rect(x+2,60,209,204),Glass);
            Plot(new Rect(x+2,60,209,204));
            ReadLabel(new Rect(235,58,165,19),"ALTITUDE  /  ALTITUDE RATE",caption,Muted,TextAnchor.MiddleCenter);
            ScaleTape(new Rect(240,96,73,121),height,height>5000?1000:height>500?100:height>50?10:2,"ALT","m");
            ScaleTape(new Rect(326,96,73,121),ship.verticalSpeed,Math.Abs(ship.verticalSpeed)>10?10:2,"RATE","m/s");
            bool armed=acceleration>gravity, brake=armed && ship.verticalSpeed < -2 && height<1.2*brakeHeight;
            Fill(new Rect(239,241,160,23),brake?new Color(.49f,.31f,.10f):Glass);
            ReadLabel(new Rect(239,241,160,23),!safeSite?"CHECK FOOTPRINT":brake?"BRAKE":"RADAR TRACK",caption,
                      brake||!safeSite?Amber:Phosphor,TextAnchor.MiddleCenter);
            Reading(0,0,"GROUND RNG",distance.ToString("N0"),"m");
            Reading(1,0,"BEARING",bearing.ToString("000"),"°");
            Reading(0,1,"HORIZ SPEED",ship.horizontalSrfSpeed.ToString("0.0"),"m/s");
            Reading(1,1,"BRAKE ALT",armed?brakeHeight.ToString("N0"):"—","m");
            Fill(new Rect(x,319,392,1),Metal);
            Mark(new Vector2(20,334),0,Phosphor);ReadLabel(new Rect(31,324,61,20),"Aim",face,Enamel,TextAnchor.MiddleLeft);
            Mark(new Vector2(87,334),1,Amber);ReadLabel(new Rect(99,324,65,20),"Beacon",face,Enamel,TextAnchor.MiddleLeft);
            Mark(new Vector2(167,334),2,new Color(1,.49f,.34f));ReadLabel(new Rect(180,324,61,20),"Impact",face,Enamel,TextAnchor.MiddleLeft);
            ReadLabel(new Rect(246,324,153,20),"Vector   /   10 s drift",face,Ice,TextAnchor.MiddleRight);
            ReadLabel(new Rect(14,349,91,19),"THRUST OFF",caption,Muted,TextAnchor.MiddleLeft);
            ReadLabel(new Rect(105,349,295,19),prediction,face,Enamel,TextAnchor.MiddleRight);
            Fill(new Rect(x,375,392,1),Metal);
            float keyWidth=94;
            string[] switches={"Range","Next target","Map target","Stow"};
            for(int i=0;i<switches.Length;i++) {
                float left=x+i*99;
                if (!GUI.Button(new Rect(left,404,keyWidth,30),switches[i],switchFace)) continue;
                if(i==0) {rangeMode=(rangeMode+1)%(Ranges.Length+1);UpdateTerrain();}
                else if(i==1) {int j=beacons.IndexOf(target)+1;Select(j>=beacons.Count?null:beacons[j]);}
                else if(i==2) Acquire();
                else {button?.SetFalse(false);Close();}
            }
            string scaleText=scale>=1000?(scale/1000).ToString("0.#")+" km":scale.ToString("0")+" m";
            ReadLabel(new Rect(x,380,392,21),(rangeMode==0?"AUTO RANGE    ":"MANUAL RANGE    ")+scaleText,caption,Muted,TextAnchor.MiddleLeft);
            GUI.DragWindow(new Rect(0,0,PanelWidth,23));
        }
    }
}
