using System;
using System.Linq;
using ContractConfigurator;
using Contracts;
using Expansions.Serenity;
using ModuleWheels;
using UnityEngine;

namespace FAMSeasons
{
    internal sealed class YardComputerReading
    {
        internal readonly ExpansionSite Site;
        internal readonly int Step;
        internal readonly string Title, Instruction;

        internal YardComputerReading(ExpansionSite site, int step, string title, string instruction)
        {
            Site = site;
            Step = step;
            Title = title;
            Instruction = instruction;
        }
    }

    [KSPAddon(KSPAddon.Startup.Flight, false)]
    internal sealed class YardAssemblyComputer : MonoBehaviour
    {
        private static YardAssemblyComputer instance;
        private const float Width = 646, Height = 598;
        private static readonly Color Case = new Color(.15f,.18f,.15f), Glass = new Color(.045f,.073f,.053f),
            Ink = new Color(.77f,.87f,.73f), Dim = new Color(.48f,.56f,.47f), Amber = new Color(.98f,.77f,.48f),
            Green = new Color(.60f,.84f,.52f), Seam = new Color(.31f,.38f,.30f);
        private static readonly (string role, string label, Rect box)[] Modules = {
            ("habitat","JAMESTOWN",new Rect(29,150,108,44)),
            ("passage","PASSAGE",new Rect(149,150,106,44)),
            ("junction","CONTROL ROOM",new Rect(267,150,112,44)),
            ("collar","COLLAR",new Rect(391,150,102,44)),
            ("hall","POWER HALL",new Rect(505,150,112,44)),
            ("crown","SOLAR CROWN",new Rect(267,77,112,44)),
            ("elbow","ELBOW",new Rect(391,77,102,44)),
            ("lab","LABORATORY",new Rect(505,77,112,44)),
        };

        private Rect window = new Rect(24,62,Width,Height);
        private FAMYardLiftControls tractor;
        private FAMScenarioObjectives mission;
        private YardComputerReading reading;
        private bool hidden;
        private float nextRead;
        private GUIStyle windowFace, label, small, heading, title, button;
        private Texture2D keyFace, keyHover, keyDown;
        private Font font;
        private Action pending;
        private Vector2 instructionScroll;
        private string displayedInstruction;

        internal static void Open(FAMYardLiftControls source)
        {
            if (instance == null || source?.part?.partInfo.name != "famExpansionTransporter") return;
            instance.tractor = source;
            instance.nextRead = 0;
        }

        private void Awake()
        {
            instance = this;
            GameEvents.onHideUI.Add(Hide);
            GameEvents.onShowUI.Add(Show);
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
            GameEvents.onHideUI.Remove(Hide);
            GameEvents.onShowUI.Remove(Show);
            if (keyFace != null) Destroy(keyFace);
            if (keyHover != null) Destroy(keyHover);
            if (keyDown != null) Destroy(keyDown);
            if (font != null) Destroy(font);
        }

        private void Show() => hidden = false;
        private void Hide() => hidden = true;

        private void Update()
        {
            if (tractor == null) return;
            var action = pending;
            pending = null;
            if (Ready) action?.Invoke();
            if (Time.unscaledTime < nextRead) return;
            nextRead = Time.unscaledTime + .45f;
            if (mission == null) mission = FindObjectOfType<FAMScenarioObjectives>();
            uint id = tractor.part.persistentId;
            reading = mission?.ReadYardComputer(id);
            if (reading != null || ContractSystem.Instance == null) return;
            reading = ContractSystem.Instance.Contracts.OfType<ConfiguredContract>()
                .Where(c => c.subType == "FAMS2JamestownExpansion")
                .SelectMany(c => c.Behaviours.OfType<SeasonTwoFlightLog>())
                .Select(log => log.ReadYardComputer(id)).FirstOrDefault(view => view != null);
        }

        private bool Ready => tractor?.vessel != null && tractor.vessel == FlightGlobals.ActiveVessel &&
            !tractor.vessel.packed && tractor.vessel.IsControllable;

        private void OnGUI()
        {
            if (tractor == null || hidden || !FlightGlobals.ready) return;
            if (windowFace == null) Styles();
            float scale = Mathf.Min(1, (Screen.width-12)/Width, (Screen.height-30)/Height);
            window.x = Mathf.Clamp(window.x,0,Mathf.Max(0,Screen.width/scale-Width));
            window.y = Mathf.Clamp(window.y,0,Mathf.Max(0,Screen.height/scale-Height));
            var previous = GUI.matrix;
            GUI.matrix = previous * Matrix4x4.Scale(new Vector3(scale,scale,1));
            window = GUI.Window(GetInstanceID(),window,Draw,"",windowFace);
            GUI.matrix = previous;
        }

        private void Draw(int id)
        {
            Fill(new Rect(0,0,Width,Height),Case);
            Caption(new Rect(15,9,500,24),"JAMESTOWN  /  YARD CONTROL",title,Ink);
            if (GUI.Button(new Rect(554,10,75,22),"Close",button)) tractor = null;
            if (tractor == null) return;
            DrawSchematic();
            DrawWorkOrder();
            DrawHardware();
            GUI.DragWindow(new Rect(0,0,540,37));
        }

        private void DrawSchematic()
        {
            Frame(new Rect(15,45,616,163));
            Caption(new Rect(26,49,360,20),"ASSEMBLY SCHEMATIC",heading,Ink);
            for (int i=1;i<=4;i++)
                Fill(new Rect(Modules[i-1].box.xMax,171,Modules[i].box.xMin-Modules[i-1].box.xMax,2),Connection(Modules[i].role));
            Fill(new Rect(322,121,2,29),Connection("crown"));
            var elbow = Connection("elbow");
            Fill(new Rect(442,121,2,15),elbow);
            Fill(new Rect(350,135,94,2),elbow);
            Fill(new Rect(350,135,2,15),elbow);
            Fill(new Rect(493,98,12,2),Connection("lab"));

            foreach (var node in Modules)
            {
                var colour = Connection(node.role);
                var load = Load(node.role);
                string state = node.role == "habitat" ? "ANCHOR" : load?.Berthed == true ? "DOCKED" :
                    load?.Gripped == true ? "ON HOOK" : load?.Released == true ? "READY" : reading == null ? "PLANNED" : "STAGED";
                Fill(node.box,colour);
                Fill(new Rect(node.box.x+1,node.box.y+1,node.box.width-2,node.box.height-2),Glass);
                Caption(new Rect(node.box.x+4,node.box.y+3,node.box.width-8,20),node.label,heading,colour);
                Caption(new Rect(node.box.x+4,node.box.y+23,node.box.width-8,16),state,small,colour);
            }
        }

        private YardLoad Load(string role)
        {
            return reading?.Site != null && reading.Site.Loads.TryGetValue(role,out var load) ? load : null;
        }

        private Color Connection(string role)
        {
            if (role == "habitat" || Load(role)?.Berthed == true) return Green;
            int current = (reading?.Step ?? 0)-2;
            return current >= 0 && current < YardProgress.Roles.Length && YardProgress.Roles[current] == role ||
                Load(role)?.Gripped == true ? Amber : Dim;
        }

        private void DrawWorkOrder()
        {
            Frame(new Rect(15,216,616,133));
            var step = reading == null ? "ASSEMBLY PLAN" : reading.Step >= YardProgress.Phases.Length ? "COMPLETE" :
                $"STEP {reading.Step+1:00} / {YardProgress.Phases.Length:00}";
            Caption(new Rect(26,221,124,20),step,heading,Amber);
            Caption(new Rect(153,221,462,20),reading?.Title ?? "No active Jamestown yard assignment",heading,Ink);
            string instruction = reading?.Instruction ??
                "Build outward from the original habitat through the passage and control room. The elbow connects the rear lab, the crown sits on the roof, and the short collar connects the power hall.";
            if (displayedInstruction != instruction)
            {
                displayedInstruction = instruction;
                instructionScroll = Vector2.zero;
            }
            var viewport = new Rect(26,247,588,96);
            var content = new Rect(0,0,572,Mathf.Max(viewport.height,label.CalcHeight(new GUIContent(instruction),572)));
            instructionScroll = GUI.BeginScrollView(viewport,instructionScroll,content);
            Caption(content,instruction,label,Ink);
            GUI.EndScrollView();
        }

        private void DrawHardware()
        {
            Frame(new Rect(15,357,616,226));
            var vehicle = tractor.vessel;
            if (vehicle == null) return;
            var jib = vehicle.parts.FirstOrDefault(p => p.partInfo.name == "famExpansionHoist");
            var table = tractor.part.FindModuleImplementing<ModuleRoboticServoPiston>();
            var boom = jib?.FindModuleImplementing<ModuleRoboticServoPiston>();
            var ballast = jib?.FindModuleImplementing<ModuleAnimateGeneric>();
            bool parked = vehicle.ActionGroups[KSPActionGroup.Brakes];
            bool canAdjust = Ready && vehicle.Landed && vehicle.srfSpeed < .22;
            Caption(new Rect(26,362,260,20),"ROVER HYDRAULICS",heading,Ink);
            Caption(new Rect(327,362,288,20),!Ready ? "SELECT TRACTOR TO OPERATE" : !canAdjust ? "STOP ROVER TO ADJUST" :
                parked ? "PARKING BRAKE SET" : "PARKING BRAKE RELEASED",small,parked && Ready ? Green : Amber);

            ServoRow(390,"Lift table",table,canAdjust);
            ServoRow(423,"Jib hook",boom,canAdjust);
            Caption(new Rect(26,458,132,22),"Counterweight",label,Ink);
            var ballastStroke = jib?.FindModelTransform("SlidingCounterweight");
            string ballastState = ballastStroke == null ? "Jib required" : ballastStroke.localPosition.z < .01f ? "Stowed" :
                ballastStroke.localPosition.z > 1.03f ? "Extended" : "Moving / partly extended";
            Key(new Rect(169,458,146,23),ballast?.animTime > .5f ? "Retract ballast" : "Extend ballast",canAdjust && ballast != null,
                () => { if (vehicle == tractor.vessel && vehicle.srfSpeed < .22 && ballast.vessel == vehicle) ballast.Toggle(); });
            Caption(new Rect(325,458,290,24),ballastState,small,ballastStroke == null ? Dim : Green);
            DrawWheelContact(vehicle,jib);

            Key(new Rect(26,543,168,26),"Use tractor control",Ready,UseTractorControl);
            Key(new Rect(205,543,190,26),parked ? "Release parking brake" : "Set parking brake",Ready,
                () => vehicle.ActionGroups.SetGroup(KSPActionGroup.Brakes,!parked));
            var hook = jib?.FindAttachNode("hook")?.attachedPart?.FindModuleImplementing<ModuleDockingNode>();
            var liftPort = tractor.part.FindAttachNode("top")?.attachedPart?.FindModuleImplementing<ModuleDockingNode>();
            bool holding = ExpansionSite.DockedMate(hook) != 0;
            var port = holding ? hook : liftPort;
            var release = ExpansionSite.DockedMate(port) == 0 ? null : new[] {
                port.Events["Undock"], port.otherNode?.Events["Undock"] }.FirstOrDefault(e => e?.active == true);
            string releaseLabel = holding ? "Undock small hook" : jib != null ? "Unhitch jib" : "Undock lift table";
            Key(new Rect(406,543,209,26),releaseLabel,canAdjust && parked && release != null,
                () => { if (vehicle == tractor.vessel && vehicle.srfSpeed < .22 && release.active) release.Invoke(); });
        }

        private void UseTractorControl()
        {
            var command = tractor.part.FindModuleImplementing<ModuleCommand>();
            if (command == null) return;
            command.SetControlPoint("forward");
            command.MakeReference();
            tractor.vessel.Autopilot.Disable();
        }

        private void ServoRow(float y, string name, ModuleRoboticServoPiston servo, bool adjustable)
        {
            Caption(new Rect(26,y,133,22),name,label,Ink);
            if (servo == null)
            {
                Caption(new Rect(169,y,350,22),"Jib required",small,Dim);
                return;
            }
            if (servo.servoIsLocked)
            {
                Key(new Rect(169,y,147,23),"Unlock",adjustable,() => servo.DisengageServoLock());
                Caption(new Rect(325,y,200,23),"Locked",small,Amber);
                return;
            }
            var limits = servo.softMinMaxExtension;
            float target = servo.targetExtension;
            Key(new Rect(169,y,78,23),"Lower",adjustable && target > limits.x,
                () => SetServo(servo,Mathf.Max(limits.x,target-.035f)));
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && adjustable;
            float value = GUI.HorizontalSlider(new Rect(258,y+6,240,15),target,limits.x,limits.y);
            GUI.enabled = enabled;
            if (adjustable && !Mathf.Approximately(value,target)) pending = () => SetServo(servo,value);
            Key(new Rect(509,y,106,23),"Raise",adjustable && target < limits.y,
                () => SetServo(servo,Mathf.Min(limits.y,target+.035f)));
            float position = Mathf.InverseLerp(limits.x,limits.y,servo.currentExtension);
            Fill(new Rect(258,y+22,240*position,2),Green);
        }

        private void SetServo(ModuleRoboticServoPiston servo, float target)
        {
            if (servo != null && servo.vessel == tractor.vessel && servo.vessel.Landed &&
                servo.vessel.srfSpeed < .22 && !servo.servoIsLocked)
                FAMScenarioObjectives.SetTableExtension(servo,target);
        }

        private void DrawWheelContact(Vessel vehicle, Part jib)
        {
            var wheels = vehicle.FindPartModulesImplementing<ModuleWheelBase>();
            Caption(new Rect(26,495,153,22),"TRACTOR CONTACT",heading,Ink);
            foreach (var axle in new[] { ("Front",-1,173), ("Mid",0,253), ("Rear",1,323) })
            {
                var contacts = wheels.Where(w => w.part.parent == tractor.part &&
                    Mathf.RoundToInt(tractor.part.transform.InverseTransformPoint(w.part.transform.position).z) == axle.Item2).ToArray();
                bool down = contacts.Length != 0 && contacts.All(w => w.isGrounded);
                Caption(new Rect(axle.Item3,495,90,22),axle.Item1 + (down ? " down" : " air"),small,down ? Green : Amber);
            }
            var rear = wheels.Where(w => w.part.parent == jib && jib != null &&
                jib.transform.InverseTransformPoint(w.part.transform.position).z > .6f).ToArray();
            bool jibDown = rear.Length != 0 && rear.All(w => w.isGrounded);
            Caption(new Rect(431,495,184,22),jib == null ? "JIB DISCONNECTED" : jibDown ? "JIB REAR DOWN" : "JIB REAR AIR",
                small,jib == null ? Dim : jibDown ? Green : Amber);
            Fill(new Rect(26,525,589,1),Seam);
        }

        private void Key(Rect rect, string text, bool ready, Action action)
        {
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && ready;
            if (GUI.Button(rect,text,button)) pending = action;
            GUI.enabled = enabled;
        }

        private static void Frame(Rect rect)
        {
            Fill(rect,Seam);
            Fill(new Rect(rect.x+1,rect.y+1,rect.width-2,rect.height-2),Glass);
        }

        private static void Fill(Rect rect, Color colour)
        {
            var previous = GUI.color;
            GUI.color = colour;
            GUI.DrawTexture(rect,Texture2D.whiteTexture);
            GUI.color = previous;
        }

        private static void Caption(Rect rect,string text,GUIStyle style,Color colour)
        {
            style.normal.textColor = colour;
            GUI.Label(rect,text,style);
        }

        private static Texture2D Face(Color colour)
        {
            var texture = new Texture2D(1,1);
            texture.SetPixel(0,0,colour);
            texture.Apply();
            return texture;
        }

        private void Styles()
        {
            font = Font.CreateDynamicFontFromOSFont(new[] { "Menlo", "Consolas", "DejaVu Sans Mono", "Courier New" }, 14);
            windowFace = new GUIStyle();
            label = new GUIStyle(GUI.skin.label) { font = font, fontSize = 13, wordWrap = true, alignment = TextAnchor.UpperLeft };
            small = new GUIStyle(label) { fontSize = 11 };
            heading = new GUIStyle(label) { fontSize = 12, fontStyle = FontStyle.Bold };
            title = new GUIStyle(heading) { fontSize = 17 };
            button = new GUIStyle(GUI.skin.button) { font = font, fontSize = 12, alignment = TextAnchor.MiddleCenter };
            keyFace = Face(new Color(.24f,.30f,.23f));
            keyHover = Face(new Color(.36f,.42f,.31f));
            keyDown = Face(new Color(.45f,.46f,.30f));
            button.normal.background = keyFace;
            button.hover.background = keyHover;
            button.active.background = keyDown;
            button.normal.textColor = button.hover.textColor = button.active.textColor = Ink;
        }
    }
}
