using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FAMSeasons
{
    // Both charts come from the surveyed model used by the scenario generators.
    // Existing careers retain their original waypoint and actual landed vessels.
    internal sealed class JamestownSite
    {
        internal sealed class Pad
        {
            internal readonly double East, North, Ground, GradeEast, GradeNorth;
            internal Pad(ConfigNode node)
            {
                East=Number(node,"east"); North=Number(node,"north"); Ground=Number(node,"ground");
                GradeEast=Number(node,"gradeEast"); GradeNorth=Number(node,"gradeNorth");
            }
        }

        static double Number(ConfigNode node,string field) => double.Parse(node.GetValue(field),CultureInfo.InvariantCulture);
        internal readonly double Latitude, Longitude, Heading, MarkerLatitude, MarkerLongitude;
        internal readonly Dictionary<string,Pad> Pads;
        readonly JamestownSite legacy;
        static JamestownSite chart;
        internal static JamestownSite Current => chart ?? (chart=new JamestownSite(GameDatabase.Instance.GetConfigNodes("FAM_JAMESTOWN_SITE").Single()));
        internal static JamestownSite Legacy => Current.legacy;

        internal JamestownSite(ConfigNode data)
        {
            Latitude=Number(data,"latitude"); Longitude=Number(data,"longitude"); Heading=Number(data,"heading");
            MarkerLatitude=Number(data,"markerLatitude"); MarkerLongitude=Number(data,"markerLongitude");
            Pads=data.GetNodes("PAD").ToDictionary(n=>n.GetValue("role"),n=>new Pad(n));
            if(data.HasNode("LEGACY_SITE")) legacy=new JamestownSite(data.GetNode("LEGACY_SITE"));
        }

        internal JamestownSite Near(double radius,double latitude,double longitude)
        {
            double separation(JamestownSite s) => SeasonTwoFlightLog.SurfaceRange(radius,latitude,longitude,s.Latitude,s.Longitude);
            var nearest=legacy!=null && separation(legacy)<separation(this) ? legacy : this;
            return separation(nearest)<=75 ? nearest : null;
        }

        internal static double Meridian(double longitude) => (longitude%360+540)%360-180;
        internal static void Offset(double radius,double latitude,double longitude,double east,double north,out double lat,out double lon)
        {
            double degree=180/Math.PI/radius;
            lat=latitude+north*degree;
            lon=Meridian(longitude+east*degree/Math.Cos(latitude*Math.PI/180));
        }
        internal void Location(double radius,string role,out double lat,out double lon)
        {
            var pad=Pads[role];
            Offset(radius,Latitude,Longitude,pad.East,pad.North,out lat,out lon);
        }
    }
}
