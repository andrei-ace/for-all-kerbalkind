// Isolated stock three-dimensional transfer and polar-capture check for the heavy cargo option.
using System;
using System.Collections;
using System.Linq;
using UnityEngine;

public sealed partial class ExpansionHardwareTest
{
    static Orbit Prediction(Vector3d position,Vector3d velocity,CelestialBody body,double time)
    {
        var prediction = new Orbit();
        prediction.UpdateFromStateVectors(position,velocity,body,time);
        return prediction;
    }

    // Universal-variable Lambert solution in the same Z-up reference frame as KSP's Orbit API.
    static bool Lambert(Vector3d r1,Vector3d r2,Vector3d normal,double seconds,double mu,
                        out Vector3d start,out Vector3d finish)
    {
        start=finish=Vector3d.zero;
        double a=r1.magnitude,b=r2.magnitude;
        double cosine=Math.Max(-1,Math.Min(1,Vector3d.Dot(r1,r2)/(a*b)));
        double sine=Math.Sqrt(Math.Max(0,1-cosine*cosine))*Math.Sign(Vector3d.Dot(Vector3d.Cross(r1,r2),normal));
        if(seconds<1 || Math.Abs(sine)<1e-7) return false;
        double transfer=sine*Math.Sqrt(a*b/(1-cosine));
        double low=-16,high=4*Math.PI*Math.PI-.001,y=0;
        for(int i=0;i<54;i++)
        {
            double z=(low+high)*.5,root=Math.Sqrt(Math.Abs(z));
            double c=.5-z/24,s=1d/6-z/120;
            if(z>1e-5) {c=(1-Math.Cos(root))/z;s=(root-Math.Sin(root))/(root*root*root);}
            if(z< -1e-5) {c=(Math.Cosh(root)-1)/(-z);s=(Math.Sinh(root)-root)/(root*root*root);}
            y=a+b+transfer*(z*s-1)/Math.Sqrt(c);
            if(y<=0) {low=z;continue;}
            double x=Math.Sqrt(y/c);
            double time=(x*x*x*s+transfer*Math.Sqrt(y))/Math.Sqrt(mu);
            if(time>seconds) high=z; else low=z;
        }
        if(y<=0) return false;
        double f=1-y/a,g=transfer*Math.Sqrt(y/mu),gd=1-y/b;
        start=(r2-r1*f)/g;
        finish=(gd*r2-r1)/g;
        return !double.IsNaN(start.sqrMagnitude) && !double.IsInfinity(start.sqrMagnitude);
    }

    sealed class Boundary
    {
        public double UT;
        public Orbit Path;
    }

    static Boundary EnterMun(Orbit path,CelestialBody mun,double start,double end)
    {
        double edge=mun.sphereOfInfluence;
        Func<double,double> outside=t=>(path.getRelativePositionAtUT(t)-mun.orbit.getRelativePositionAtUT(t)).magnitude-edge;
        double last=start;
        for(int i=1;i<=84;i++)
        {
            double next=start+(end-start)*i/84;
            if(outside(next)>0) {last=next;continue;}
            for(int j=0;j<28;j++)
            {
                double mid=(last+next)*.5;
                if(outside(mid)>0) last=mid;else next=mid;
            }
            var pos=path.getRelativePositionAtUT(next)-mun.orbit.getRelativePositionAtUT(next);
            var vel=path.getOrbitalVelocityAtUT(next)-mun.orbit.getOrbitalVelocityAtUT(next);
            return new Boundary {UT=next,Path=Prediction(pos,vel,mun,next)};
        }
        return null;
    }

    sealed class PolarBurn
    {
        public double Departure, Cost, Encounter;
        public Orbit Conic;
    }

    PolarBurn PlanPolar(CelestialBody mun)
    {
        var orbit=ship.orbit;
        var body=ship.mainBody;
        double mean=(orbit.semiMajorAxis+mun.orbit.semiMajorAxis)/2;
        double travel=Math.PI*Math.Sqrt(Math.Pow(mean,3)/body.gravParameter);
        PolarBurn best=null;double score=double.PositiveInfinity;
        for(int i=0;i<110;i++)
        {
            double depart=Now+120+orbit.period*i/110;
            var p=orbit.getRelativePositionAtUT(depart);
            var v=orbit.getOrbitalVelocityAtUT(depart);
            var normal=Vector3d.Cross(p,v).normalized;
            for(int j=0;j<6;j++)
            for(int k=0;k<8;k++)
            {
                double arrival=depart+travel*(.73+.054*j);
                var moon=mun.orbit.getRelativePositionAtUT(arrival);
                // Leave the parking orbit on an economical near-equatorial injection.
                // The B-plane burn during the outbound coast angles the polar flyby.
                var target=moon-moon.normalized*(420000+90000*k);
                Vector3d initial,final;
                if(!Lambert(p,target,normal,arrival-depart,body.gravParameter,out initial,out final))continue;
                double cost=(initial-v).magnitude;
                if(cost>1120 || cost>score+25 || Vector3d.Dot(initial-v,p.normalized)<-50)continue;
                var path=Prediction(p,initial,body,depart);
                if(path.PeA<body.atmosphereDepth)continue;
                var crossing=EnterMun(path,mun,depart,arrival+1500);
                if(crossing==null || crossing.Path.PeA<14000 || crossing.Path.PeA>85000)continue;

                double candidate=cost+Math.Abs(crossing.Path.PeA-55000)*.00025;
                if(candidate>=score)continue;
                score=candidate;
                best=new PolarBurn{Conic=path,Departure=depart,Cost=cost,Encounter=crossing.UT};
                Log($"TRANSFER candidate {cost:F1} m/s; target {crossing.Path.PeA:F0} m and {crossing.Path.inclination:F1} deg");
            }
        }
        Need(best!=null,"No physical polar departure in the available parking orbit");
        return best;
    }

    Vector3d WorldImpulse(Vector3d impulse)
    {
        var r=ship.orbit.getRelativePositionAtUT(Now).normalized;
        var t=Vector3d.Exclude(r,ship.orbit.getOrbitalVelocityAtUT(Now)).normalized;
        var radial=Up(ship);var tangent=Vector3d.Exclude(radial,ship.obt_velocity).normalized;
        return radial*Vector3d.Dot(impulse,r)+tangent*Vector3d.Dot(impulse,t)-
               Vector3d.Cross(radial,tangent)*Vector3d.Dot(impulse,Vector3d.Cross(r,t));
    }

    IEnumerator CoastHeavy(double until)
    {
        throttle=0;stick=Vector3.zero;int last=-1;
        while(Now<until)
        {
            double seconds=until-Now;
            int rate=seconds>10000?6:seconds>1500?5:seconds>300?4:seconds>70?3:seconds>20?2:seconds>6?1:0;
            if(last!=rate || rate>0 && TimeWarp.CurrentRateIndex==0){TimeWarp.SetRate(rate,false);last=rate;}
            yield return null;
        }
        TimeWarp.SetRate(0,true);
        while(ship.packed || TimeWarp.CurrentRateIndex!=0)yield return null;
    }

    IEnumerator FollowHeavy(Orbit target,double ignition,double tolerance)
    {
        var engine=Motor(ship,"famSeaUpperMotor");double start=Now,last=0;
        Need(engine.EngineIgnited,"The original upper stage must still be live");
        while(true)
        {
            var need=target.getOrbitalVelocityAtUT(Now)-ship.orbit.getOrbitalVelocityAtUT(Now);
            if(need.magnitude<tolerance && Now>=ignition)break;
            var aim=WorldImpulse(need).normalized;
            double angle=Vector3d.Angle(ship.ReferenceTransform.up,aim);
            var axis=Vector3.Cross(ship.ReferenceTransform.up,(Vector3)aim).normalized;
            if(axis==Vector3.zero && angle>150)axis=ship.ReferenceTransform.right;
            double radians=angle*Math.PI/180;
            var demand=axis*(float)Math.Min(.09,Math.Min(radians*.4,Math.Sqrt(.012*radians)));
            var correction=ship.ReferenceTransform.InverseTransformDirection(demand-ship.rootPart.rb.angularVelocity);
            stick=new Vector3(Mathf.Clamp(-50*correction.x,-1,1),Mathf.Clamp(-25*correction.y,-1,1),Mathf.Clamp(-50*correction.z,-1,1));
            throttle=Now>=ignition && angle<5 ? Mathf.Clamp01((float)(need.magnitude*ship.GetTotalMass()/engine.maxThrust)):0;
            if(Now>last){Log($"TRANSFER burn UT {Now:F1}, residual {need.magnitude:F1} m/s, attitude {angle:F1}, LF {LF(ship):F1}");last=Now+15;}
            Need(Now-start<245 && PartOf(ship,"famSeaUpperTank").GetResourceMass()>.005,"The heavy transfer stage did not close its burn");
            yield return Tick;
        }
        throttle=0;stick=Vector3.zero;yield return Tick;
    }

    IEnumerator TransferHeavy()
    {
        Need(ship.mainBody.bodyName=="Kerbin" && ship.orbit.PeA>70000,"Start from the actual heavy parking orbit");
        var mun=FlightGlobals.Bodies.Single(b=>b.bodyName=="Mun");
        double initialProp=PartOf(ship,Frame).GetResourceMass();
        double thrust=Motor(ship,"famSeaUpperMotor").maxThrust;
        double estimate=Now+40000;
        if(ship.orbit.ApA<1000000)
        {
            var plan=PlanPolar(mun);
            double ignition=plan.Departure-plan.Cost*ship.GetTotalMass()/(2*thrust);
            yield return CoastHeavy(ignition-35);
            yield return FollowHeavy(plan.Conic,ignition,1.0);
            estimate=plan.Encounter+4000;
        }
        var encounter=EnterMun(ship.orbit,mun,Now,estimate);
        Need(encounter!=null,"The real heavy cargo injection missed the Mun sphere of influence");
        Log($"TRANSFER outgoing physical orbit: lunar Pe {encounter.Path.PeA:F0} m, inclination {encounter.Path.inclination:F2} deg");
        Save("heavy-transfer");
        double crossingTime=encounter.UT;
        yield return CoastHeavy(Now+(crossingTime-Now)*.22);
        for(int i=0;i<8;i++)
        {
            var p=ship.orbit.getRelativePositionAtUT(Now);
            var v=ship.orbit.getOrbitalVelocityAtUT(Now);
            Func<Vector3d,Boundary> cross=trial=>EnterMun(Prediction(p,trial,ship.mainBody,Now),mun,Now,crossingTime+5000);
            encounter=cross(v);Need(encounter!=null,"The heavy stage lost the Mun encounter");
            if(Math.Abs(encounter.Path.PeA-30000)<5000 && Math.Abs(encounter.Path.inclination-90)<3)break;
            Func<Boundary,Vector3d> momentum=boundary=>Vector3d.Cross(boundary.Path.getRelativePositionAtUT(boundary.UT),boundary.Path.getOrbitalVelocityAtUT(boundary.UT));
            var pos=encounter.Path.getRelativePositionAtUT(encounter.UT);
            var velocity=encounter.Path.getOrbitalVelocityAtUT(encounter.UT);
            var pole=new Vector3d(0,0,1);
            var horizontal=Vector3d.Cross(pole,velocity).normalized;
            double radius=mun.Radius+30000;
            double targetH=Math.Sqrt(2*mun.gravParameter*radius+(velocity.sqrMagnitude-2*mun.gravParameter/pos.magnitude)*radius*radius);
            var h=momentum(encounter);
            if(Vector3d.Dot(h,horizontal)<0)horizontal=-horizontal;
            var gradA=Vector3d.zero;var gradB=Vector3d.zero;
            foreach(var axis in new[]{p.normalized,Vector3d.Exclude(p,v).normalized,Vector3d.Cross(p,v).normalized})
            {
                var plus=cross(v+axis*.4);var minus=cross(v-axis*.4);
                if(plus==null || minus==null)continue;
                var derivative=(momentum(plus)-momentum(minus))/.8;
                gradA+=axis*Vector3d.Dot(derivative,horizontal);
                gradB+=axis*Vector3d.Dot(derivative,pole);
            }
            double a=gradA.sqrMagnitude,b=Vector3d.Dot(gradA,gradB),d=gradB.sqrMagnitude;
            double errA=targetH-Vector3d.Dot(h,horizontal),errB=-Vector3d.Dot(h,pole);
            double determinant=a*d-b*b;
            Need(determinant>1,"Unable to measure the native B-plane correction");
            var correction=gradA*((d*errA-b*errB)/determinant)+gradB*((a*errB-b*errA)/determinant);
            correction=correction.normalized*Math.Min(75,correction.magnitude);
            Log($"TRANSFER polar targeting {correction.magnitude:F1} m/s; current {encounter.Path.PeA:F0} m by {encounter.Path.inclination:F2} deg");
            yield return FollowHeavy(Prediction(p,v+correction,ship.mainBody,Now),Now,.12);
        }
        encounter=EnterMun(ship.orbit,mun,Now,crossingTime+4500);
        Need(encounter!=null&&encounter.Path.PeA>12000,"The freighter's native midcourse pass is unsafe");
        Save("heavy-targeted");
        yield return CoastHeavy(encounter.UT+60);
        Need(ship.mainBody==mun,"The native coast did not reach the Mun");
        double peri=Now+ship.orbit.timeToPe;
        var position=ship.orbit.getRelativePositionAtUT(peri);
        var velocityAtPe=ship.orbit.getOrbitalVelocityAtUT(peri);
        var circular=Vector3d.Exclude(position,velocityAtPe).normalized*Math.Sqrt(mun.gravParameter/position.magnitude);
        double capture=(circular-velocityAtPe).magnitude;
        double start=peri-capture*ship.GetTotalMass()/(2*thrust);
        yield return CoastHeavy(start-32);
        Save("heavy-mun-approach");
        yield return FollowHeavy(Prediction(position,circular,mun,peri),start,.35);
        double fuel=PartOf(ship,"famSeaUpperTank").GetResourceMass();
        var mass=ship.GetTotalMass();
        double dv=Motor(ship,"famSeaUpperMotor").atmosphereCurve.Evaluate(0)*9.80665*Math.Log(mass/(mass-fuel));
        Need(ship.orbit.eccentricity<1 && ship.orbit.PeA>12000 && Math.Abs(ship.orbit.inclination-90)<14 &&
             Math.Abs(initialProp-PartOf(ship,Frame).GetResourceMass())<.005,"Heavy cargo did not achieve a usable intact polar capture");
        Log($"POLAR CAPTURE real transit {ship.orbit.PeA:F0} x {ship.orbit.ApA:F0} m, inclination {ship.orbit.inclination:F2}, upper {fuel:F3} t / {dv:F0} m/s, independent hall {initialProp:F3} t");
        Save("heavy-polar-capture");
    }
}
