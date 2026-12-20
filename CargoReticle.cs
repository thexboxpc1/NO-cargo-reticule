using System.Collections.Generic;
using System.Reflection;
using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx;
using HarmonyLib;
using NuclearOption.Networking;
using NuclearOption.PhysicalHUD;
using NuclearOption.UIStyleSystem;
using TMPro;
using UnityEngine.UI;
using UnityEngine;

namespace CargoReticleMod
{
    [BepInPlugin(GUID, "Cargo CCIP / CCRP Reticle", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string GUID = "community.nuclearoption.cargoreticle";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> AutoDeploy;
        internal static ConfigEntry<float> HostExtraDelay;
        internal static ConfigEntry<float> ClientExtraDelay;
        internal static ConfigEntry<bool> AutoPing;
        internal static ConfigEntry<float> PingFactor;
        internal static ConfigEntry<float> ServerPollDelay;
        internal static ConfigEntry<float> PingOffset;
        internal static ConfigEntry<float> DoorOpenMargin;
        internal static ConfigEntry<float> LateWindow;
        internal static ConfigEntry<bool> DebugLog;
        internal static ConfigEntry<bool> DropOnFirstPress;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "Master switch for the cargo reticle.");
            AutoDeploy = Config.Bind("CCRP", "AutoDeploy", true,
                "In CCRP mode (a unit is selected) holding the trigger waits for the release point and drops automatically.");
            DoorOpenMargin = Config.Bind("CCRP", "DoorOpenMargin", 0.6f,
                "Seconds of extra margin when pre-opening the doors during an auto-deploy.");
            LateWindow = Config.Bind("CCRP", "LateWindow", 1.5f,
                "If the trigger is already held and the release point passed by less than this many seconds, still drop. Older than this: do nothing.");
            HostExtraDelay = Config.Bind("Timing", "HostExtraDelay", 0.0f,
                "Extra seconds between pressing drop and the cargo leaving the aircraft when you are the host.");
            ClientExtraDelay = Config.Bind("Timing", "ClientExtraDelay", 0.15f,
                "Fixed extra seconds when you are a client. Only used when AutoPing is off or no measurement is available yet.");
            AutoPing = Config.Bind("Timing", "AutoPing", true,
                "Client only: measure the connection's round-trip time automatically (smoothed) instead of using ClientExtraDelay.");
            PingFactor = Config.Bind("Timing", "PingFactor", 1.0f,
                "Auto ping: how many round trips of delay to assume between pressing drop and the cargo leaving (1 = one full round trip).");
            ServerPollDelay = Config.Bind("Timing", "ServerPollDelay", 0.05f,
                "Auto ping: fixed seconds added for the server's door poll.");
            PingOffset = Config.Bind("Timing", "PingOffset", 0.0f,
                "Auto ping: extra seconds (can be negative) added on top of the measured delay for fine tuning.");
            DebugLog = Config.Bind("General", "DebugLog", false, "Log solver results.");
            DropOnFirstPress = Config.Bind("General", "DropOnFirstPress", true,
                "A press while the bay door is closed opens the door and then drops one cargo as soon as it is open, " +
                "instead of only opening the door (vanilla needs a second press). Off = vanilla behaviour.");

            new Harmony(GUID).PatchAll(typeof(Plugin).Assembly);
            Logger.LogInfo("Cargo reticle loaded");
        }
    }

    [HarmonyPatch(typeof(HUDCargoState), nameof(HUDCargoState.UpdateWeaponDisplay))]
    internal static class HudUpdatePatch
    {
        private static void Postfix(HUDCargoState __instance, Aircraft aircraft, System.Collections.Generic.List<Unit> targetList)
        {
            try
            {
                CargoReticle.Gate("HUDCargoState.UpdateWeaponDisplay patch is firing");
                var r = __instance.GetComponent<CargoReticle>();
                if (r == null) r = __instance.gameObject.AddComponent<CargoReticle>();
                r.Tick(aircraft, targetList);
            }
            catch (Exception e)
            {
                CargoReticle.Gate("ERROR in 2D HUD update: " + e);
            }
        }
    }

    // 3D physical HUD: the game only calls the base UpdateWeaponDisplay for PhysicalHUDCargoState, so hook the per-frame
    // update that drives physical weapon states instead.
    [HarmonyPatch(typeof(CombatHUD), nameof(CombatHUD.UpdatePhysicalWeaponState))]
    internal static class PhysicalHudUpdatePatch
    {
        private static readonly System.Reflection.FieldInfo FState = AccessTools.Field(typeof(CombatHUD), "weaponState");
        private static readonly System.Reflection.FieldInfo FTargets = AccessTools.Field(typeof(CombatHUD), "targetList");

        private static void Postfix(CombatHUD __instance)
        {
            try
            {
                var st = FState.GetValue(__instance) as NuclearOption.PhysicalHUD.PhysicalHUDCargoState;
                if (st == null || __instance.aircraft == null) return;
                CargoReticle.Gate("PhysicalHUD cargo update patch is firing");
                var r = st.GetComponent<CargoReticle>();
                if (r == null) r = st.gameObject.AddComponent<CargoReticle>();
                r.Tick(__instance.aircraft, FTargets.GetValue(__instance) as System.Collections.Generic.List<Unit>, true);
            }
            catch (Exception e)
            {
                CargoReticle.Gate("ERROR in 3D HUD update: " + e);
            }
        }
    }

    // Diagnostic only: reports which HUD mode / weapon-state class is active, so we can see
    // whether the 2D HUDCargoState (which this mod hooks) or a 3D PhysicalHUD state is in use.
    [HarmonyPatch(typeof(CombatHUD), "LateUpdate")]
    internal static class HudModeDiagPatch
    {
        private static void Postfix(CombatHUD __instance)
        {
            try
            {
                if (__instance.aircraft == null) return;
                var ws = AccessTools.Field(typeof(CombatHUD), "currentWeaponStation").GetValue(__instance) as WeaponStation;
                var info = ws != null ? ws.WeaponInfo : null;
                var mgr = SceneSingleton<NuclearOption.PhysicalHUD.HUDModeManager>.i;
                bool phys = mgr != null && mgr.IsPhysical3D;
                var wsObj = AccessTools.Field(typeof(CombatHUD), "weaponState").GetValue(__instance) as UnityEngine.Object;
                string state = wsObj != null ? wsObj.GetType().Name : "null";
                string flags = info != null ? $"cargo={info.cargo} troops={info.troops} bomb={info.bomb} sling={info.sling}" : "no weaponInfo";
                CargoReticle.Gate($"HUD mode: physical3D={phys} weaponState={state} station={(ws != null)} {flags}");
            }
            catch (Exception e) { CargoReticle.Gate("HudModeDiag error: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.Fire))]
    internal static class FirePatch
    {
        // Returning false swallows the vanilla trigger press (used in CCRP so the mod decides when to drop).
        private static bool Prefix(WeaponManager __instance)
        {
            try
            {
                CargoReticle.Gate("WeaponManager.Fire patch is firing");
                bool passThrough = CargoReticle.Bypass || !CargoReticle.InterceptFire(__instance);
                if (passThrough)
                {
                    // Only a press that really reaches the game can be the door's open command.
                    var fireUc = __instance.currentWeaponStation != null ? __instance.currentWeaponStation.GetNextCargo() : null;
                    if (fireUc != null) Doors.NoteFire(fireUc);
                }
                return passThrough;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError(e);
                return true;
            }
        }
    }

    // Vanilla: with the bay door closed, a press only opens it and a second press is needed to actually drop.
    // The game already has a server-side "open the doors, wait until they are open, then deploy" path
    // (UnitCargo.ServerCargoDrop, which is also where a press with the door open ends up), so a closed-door press
    // is sent down that path instead of the open-only branch. Nothing is simulated by the mod: the server drops
    // the cargo at the moment its own door reports open. How many cargo are dropped after that (one for a short press,
    // more while the trigger is held) is left entirely to the game: once the door is open this patch steps aside.
    [HarmonyPatch(typeof(UnitCargo), nameof(UnitCargo.Fire))]
    internal static class CargoFirstPressDropPatch
    {
        private static readonly MethodInfo MIsDeploying = AccessTools.Method(typeof(UnitCargo), "IsDeploying");
        private static readonly MethodInfo MDoorsOpen = AccessTools.Method(typeof(UnitCargo), "DoorsOpenOrDestroyed");
        private static readonly MethodInfo MIndexInStation = AccessTools.Method(typeof(UnitCargo), "GetIndexInStation");

        private static bool Prefix(UnitCargo __instance, Unit owner, WeaponStation weaponStation)
        {
            try
            {
                if (!Plugin.DropOnFirstPress.Value) return true;
                if (CargoReticle.Bypass) return true;                       // the mod's own CCRP door pre-open must stay open-only
                if (MIsDeploying == null || MDoorsOpen == null || MIndexInStation == null) return true;
                if (!CargoReticle.IsLocalAircraft(owner)) return true;      // only the player's own aircraft
                if (CargoReticle.CcrpSelected(owner)) return true;          // CCRP (unit selected): the mod times the drop, keep vanilla open-only
                if ((bool)MIsDeploying.Invoke(__instance, null)) return true;   // vanilla returns here anyway
                if ((bool)MDoorsOpen.Invoke(__instance, null)) return true;     // door already open: vanilla drops

                __instance.SpringOpenBayDoors();                            // same local door command vanilla gives
                if (owner.IsServer)
                {
                    __instance.ServerCargoDrop();                           // opens the doors, deploys once they are open
                }
                else if (owner.HasAuthority)
                {
                    byte index = (byte)MIndexInStation.Invoke(__instance, null);
                    __instance.GetAircraft().CmdCargoDrop(weaponStation.Number, index);
                }
                else return true;
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError(e);
                return true;                                                // on any problem fall back to vanilla
            }
        }
    }

    /// <summary>Everything the simulation needs to know about one kind of cargo, read from the game's own prefabs.</summary>
    internal sealed class DropParams
    {
        public UnitDefinition Def;
        public float Mass = 1000f;
        public float Length = 1f;
        public float BodyDragK;        // airDragCoef * height^2 / mass  (a = K * |v|^2)
        public float LinearDamping;
        public bool HasChute;
        public float ChuteDelay = 1f;
        public int ChuteCount;
        public float CanopyMassTotal = 1f;
        public float LineSpringTotal = 1f;
        public float SlackLength;
        public float OpenRate = 1f;
        public float MaxDragTotal;
        public AnimationCurve DragCurve;
        public float TensionCap = float.MaxValue;
        public string Summary = "";

        private static readonly Dictionary<UnitDefinition, DropParams> cache = new Dictionary<UnitDefinition, DropParams>();

        public static DropParams Get(UnitDefinition def)
        {
            if (def == null) return null;
            if (cache.TryGetValue(def, out var p) && p != null) return p;
            try { p = Build(def); }
            catch (Exception e) { Plugin.Log.LogError("Could not read cargo parameters for " + def.unitName + ": " + e); p = null; }
            cache[def] = p;
            return p;
        }

        private static T F<T>(object o, string name, T fallback = default)
        {
            var f = AccessTools.Field(o.GetType(), name);
            if (f == null) return fallback;
            object v = f.GetValue(o);
            return v is T t ? t : fallback;
        }

        private static DropParams Build(UnitDefinition def)
        {
            var p = new DropParams { Def = def, Mass = Mathf.Max(def.mass, 1f), Length = def.length };
            GameObject prefab = def.unitPrefab;
            GameObject chutePrefab = null;

            if (prefab != null)
            {
                var rb = prefab.GetComponent<Rigidbody>();
                if (rb != null) p.LinearDamping = rb.linearDamping;

                if (prefab.TryGetComponent<Container>(out var container))
                {
                    float coef = F<float>(container, "airDragCoef");
                    var box = prefab.GetComponent<BoxCollider>();
                    float h = box != null ? box.size.y : def.height;
                    p.BodyDragK = coef * h * h / p.Mass;
                    chutePrefab = F<GameObject>(container, "parachuteSystem");
                }
                else if (prefab.TryGetComponent<GroundVehicle>(out var gv))
                {
                    chutePrefab = F<GameObject>(gv, "parachuteSystem");
                }
            }

            if (chutePrefab != null)
            {
                var cds = chutePrefab.GetComponent<CargoDeploymentSystem>();
                var list = cds != null ? F<List<Parachute>>(cds, "listParachutes") : null;
                if (list == null || list.Count == 0)
                    list = new List<Parachute>(chutePrefab.GetComponentsInChildren<Parachute>(true));

                if (cds != null && list.Count > 0 && list[0] != null)
                {
                    var c = list[0];
                    int n = list.Count;
                    float rdr = Mathf.Max(F<float>(cds, "relativeDescentRate", 1f), 0.01f);
                    p.HasChute = true;
                    p.ChuteCount = n;
                    p.ChuteDelay = F<float>(cds, "chuteDelay", 1f);
                    p.CanopyMassTotal = Mathf.Max(F<float>(c, "canopyMass", 1f), 0.01f) * n;
                    p.LineSpringTotal = F<float>(c, "lineSpring") * n;
                    p.SlackLength = F<float>(c, "lineSlackLength");
                    p.OpenRate = F<float>(c, "openRate", 1f);
                    p.DragCurve = F<AnimationCurve>(c, "chuteDrag");
                    // CargoDeploymentSystem.Initialize: each chute gets mass / (relativeDescentRate * count)
                    p.MaxDragTotal = p.Mass / rdr;
                    p.TensionCap = p.Mass * 200f;
                    if (p.DragCurve == null) p.HasChute = false;
                }
            }

            p.Summary = def.unitName + ": mass " + p.Mass.ToString("F0") + " kg, " +
                        (p.HasChute ? p.ChuteCount + " chute(s), deploy delay " + p.ChuteDelay.ToString("F1") + " s" : "no parachute");
            Plugin.Log.LogInfo("Cargo params -> " + p.Summary);
            return p;
        }
    }

    /// <summary>Numerical copy of what the game does to a dropped unit: free fall with body drag, then the parachute canopy/line model.</summary>
    internal static class DropSim
    {
        public struct Result
        {
            public bool ok;
            public Vector3 impact;   // global coordinates
            public float tof;        // seconds from release to ground contact
        }

        private const float G = 9.81f;
        private const float MaxTime = 240f;

        /// <param name="groundY">Global height of the ground. NaN = ray-cast the real terrain and use sea level.</param>
        public static Result Run(DropParams p, Vector3 pos, Vector3 vel, float groundY)
        {
            var res = new Result();
            bool useRay = float.IsNaN(groundY);
            var level = NetworkSceneSingleton<LevelInfo>.i;
            var density = GameAssets.i.airDensityAltitude;

            Vector3 wind = level != null ? level.GetWind(new GlobalPosition(pos)) : Vector3.zero;
            float nextWind = 0f;

            float t = 0f;
            bool chute = false;
            Vector3 c = Vector3.zero, cv = Vector3.zero;
            float open = 0f;

            Vector3 segStart = pos;
            float segStartT = 0f;
            const float RayStartT = 0.4f;
            float segLen = 0.5f;
            int guard = 0;

            while (t < MaxTime && guard++ < 20000)
            {
                float dt = t < 12f ? 0.02f : 0.05f;
                if (t >= nextWind)
                {
                    if (level != null) wind = level.GetWind(new GlobalPosition(pos));
                    nextWind = t + 0.25f;
                }

                Vector3 prev = pos;
                Vector3 acc = new Vector3(0f, -G, 0f);
                Vector3 vr = vel - wind;
                float sq = vr.sqrMagnitude;
                if (p.BodyDragK > 0f && sq > 1e-4f) acc -= vr / Mathf.Sqrt(sq) * (sq * p.BodyDragK);
                if (p.LinearDamping > 0f) acc -= vel * p.LinearDamping;

                if (p.HasChute && t >= p.ChuteDelay)
                {
                    if (!chute)
                    {
                        chute = true;
                        Vector3 vn = vel.sqrMagnitude > 1e-6f ? vel.normalized : Vector3.down;
                        c = pos - vn * 2f;
                        cv = vel;
                        open = 0f;
                    }
                    Vector3 lineVec = c - pos;
                    float len = lineVec.magnitude;
                    Vector3 lineDir = len > 1e-4f ? lineVec / len : Vector3.up;
                    float tension = Mathf.Max(len - p.SlackLength, 0f) * p.LineSpringTotal;
                    Vector3 relc = cv - wind;
                    float mag = relc.magnitude;
                    float dens = density.Evaluate(pos.y * 0.001f);
                    float num2 = p.MaxDragTotal * p.DragCurve.Evaluate(open) * dens;
                    Vector3 cf = p.CanopyMassTotal * G * Vector3.down - lineDir * tension - relc * num2;
                    open = Mathf.Clamp01(open + Mathf.Min(mag * 0.03f, p.OpenRate) * dt);
                    acc += lineDir * (Mathf.Min(tension, p.TensionCap) / p.Mass);
                    cv += cf / p.CanopyMassTotal * dt;
                    c += cv * dt;
                    Vector3 h = c - pos + (wind.sqrMagnitude > 1e-6f ? wind.normalized : Vector3.zero);
                    h.y = 0f;
                    c += ((h.sqrMagnitude > 1e-6f ? h.normalized : Vector3.zero) - Vector3.up) * dt; // the game's visual drift is real motion
                }

                vel += acc * dt;
                pos += vel * dt;
                t += dt;
                if (float.IsNaN(pos.y) || float.IsNaN(vel.y)) return res;

                if (!useRay)
                {
                    if (pos.y <= groundY)
                    {
                        float denom = prev.y - pos.y;
                        float f = denom > 1e-5f ? Mathf.Clamp01((prev.y - groundY) / denom) : 1f;
                        res.ok = true;
                        res.impact = Vector3.Lerp(prev, pos, f);
                        res.tof = t - dt + f * dt;
                        return res;
                    }
                }
                else
                {
                    if (pos.y <= 0f)
                    {
                        float denom = prev.y - pos.y;
                        float f = denom > 1e-5f ? Mathf.Clamp01(prev.y / denom) : 1f;
                        res.ok = true;
                        res.impact = Vector3.Lerp(prev, pos, f);
                        res.impact.y = 0f;
                        res.tof = t - dt + f * dt;
                        return res;
                    }
                    if (t >= RayStartT && t - segStartT >= segLen)
                    {
                        if (RayHit(segStart, pos, out Vector3 hit))
                        {
                            float full = (pos - segStart).magnitude;
                            float f = full > 1e-4f ? (hit - segStart).magnitude / full : 1f;
                            res.ok = true;
                            res.impact = hit;
                            res.tof = segStartT + f * (t - segStartT);
                            return res;
                        }
                        segStart = pos;
                        segStartT = t;
                        if (t > 20f) segLen = 1f;
                    }
                    else if (t < RayStartT)
                    {
                        segStart = pos;
                        segStartT = t;
                    }
                }
            }
            return res;
        }

        private static bool RayHit(Vector3 aGlobal, Vector3 bGlobal, out Vector3 hitGlobal)
        {
            Vector3 a = new GlobalPosition(aGlobal).ToLocalPosition();
            Vector3 b = new GlobalPosition(bGlobal).ToLocalPosition();
            if (Physics.Linecast(a, b, out RaycastHit h, ~(int)PhysicsLayers.ExclusionZonesMask))
            {
                hitGlobal = h.point.ToGlobalPosition().AsVector3();
                return true;
            }
            hitGlobal = default;
            return false;
        }
    }

    /// <summary>Where and how fast the cargo leaves the aircraft, and how long the unload slide takes.</summary>
    internal struct ReleaseGeometry
    {
        public bool valid;
        public Vector3 pos;        // global release point if released right now
        public Vector3 vel;        // aircraft velocity
        public Vector3 cargoDir;   // forward vector of the cargo (the slide is along -this)
        public float slideTime;    // seconds from "deploy started" to the unit spawning
        public float cargoSpeed;   // rearward speed gained during the slide

        private static readonly MethodInfo tryNext = AccessTools.Method(typeof(UnitCargo), "TryGetNextCarriedUnit");

        // Mirrors CarriedUnit.Deploy(): the unit starts at z = -dimZ/2 + length/2 and slides back at g until z <= -(dimZ/2 + 5).
        public static ReleaseGeometry Compute(Aircraft a, UnitCargo uc, DropParams p)
        {
            var g = new ReleaseGeometry();
            Rigidbody rb = a.rb;
            if (rb == null) return g;
            float dimZ = uc.CargoLimits.dimensions.z;
            const float deployLength = 5f;
            float slide = p.Length * 0.5f + deployLength;
            g.slideTime = Mathf.Sqrt(2f * slide / 9.81f);
            g.cargoSpeed = 9.81f * g.slideTime;
            g.vel = rb.linearVelocity;

            Vector3 releaseWorld;
            Vector3 dir = a.transform.forward;
            try
            {
                var args = new object[] { null };
                if (tryNext != null && (bool)tryNext.Invoke(uc, args) && args[0] is CarriedUnit cu)
                {
                    Transform parent = cu.transform.parent;
                    float y = cu.transform.localPosition.y;
                    Vector3 local = new Vector3(0f, y, -(dimZ * 0.5f + deployLength));
                    releaseWorld = parent != null ? parent.TransformPoint(local) : cu.transform.position - cu.transform.forward * slide;
                    dir = cu.transform.forward;
                }
                else
                {
                    releaseWorld = uc.transform.position - dir * (dimZ * 0.5f + deployLength);
                }
            }
            catch
            {
                releaseWorld = uc.transform.position - dir * (dimZ * 0.5f + deployLength);
            }
            g.pos = releaseWorld.ToGlobalPosition().AsVector3();
            g.cargoDir = dir;
            g.valid = true;
            return g;
        }
    }

    /// <summary>
    /// Reads door state from whichever door the cargo hardpoint uses (BayDoor, CargoRamp or any subclass) and learns, per door type,
    /// how long the door really takes to open by timing it from the open command until IsOpen() turns true.
    /// </summary>
    internal static class Doors
    {
        public struct State
        {
            public bool hasDoor;
            public bool open;
            public float remaining;   // seconds until IsOpen() turns true if the open command is given now (or is already running)
            public float timer;       // seconds before the door starts closing again
            public bool learned;      // remaining comes from a measured opening time
            public bool unknown;      // no measurement and no usable estimate yet
        }

        private sealed class Tracker
        {
            public bool opening;
            public float startT, lastFireT = -10f, lastCmdT = -10f, lastIncT = -10f, lastP;
            public bool haveP;
        }

        private static readonly FieldInfo fHardpoint = AccessTools.Field(typeof(Weapon), "hardpoint");
        private static readonly FieldInfo fHinge = AccessTools.Field(typeof(BayDoor), "hingeAngle");
        private static readonly FieldInfo fSpeed = AccessTools.Field(typeof(BayDoor), "openSpeed");
        private static readonly FieldInfo fAmount = AccessTools.Field(typeof(BayDoor), "openAmount");
        private static readonly FieldInfo fTimer = AccessTools.Field(typeof(BayDoor), "openTimer");
        private static readonly FieldInfo fAngle = AccessTools.Field(typeof(CargoRamp), "currentAngle");

        private static readonly System.Collections.Generic.Dictionary<int, Tracker> trackers = new System.Collections.Generic.Dictionary<int, Tracker>();
        private static readonly System.Collections.Generic.Dictionary<string, float> learnedTimes = new System.Collections.Generic.Dictionary<string, float>();

        public static BayDoor Get(UnitCargo uc)
        {
            var hp = fHardpoint?.GetValue(uc) as Hardpoint;
            return hp != null ? hp.GetCargoDoor() : null;
        }

        private static Tracker T(BayDoor d)
        {
            int id = d.GetInstanceID();
            if (!trackers.TryGetValue(id, out var t)) { t = new Tracker(); trackers[id] = t; }
            return t;
        }

        private static string Key(BayDoor d) => d.GetType().FullName;

        private static float ReadTimer(BayDoor d) { try { return (float)fTimer.GetValue(d); } catch { return 0f; } }

        // Larger = more open, for any door type that exposes openAmount (all BayDoor subclasses) or the ramp angle.
        private static float Progress(BayDoor d)
        {
            try
            {
                if (d is CargoRamp)
                {
                    float hinge = (float)fHinge.GetValue(d);
                    float cur = (float)fAngle.GetValue(d);
                    return -Mathf.Abs(hinge - cur) / 90f;
                }
                return (float)fAmount.GetValue(d);
            }
            catch { return 0f; }
        }

        // Estimate from the door's own opening speed (-1 if the door gives us nothing usable).
        private static float Estimate(BayDoor d)
        {
            try
            {
                float speed = Mathf.Abs((float)fSpeed.GetValue(d));
                if (speed < 1e-4f) return -1f;
                if (d is CargoRamp)
                {
                    float hinge = (float)fHinge.GetValue(d);
                    float cur = (float)fAngle.GetValue(d);
                    return Mathf.Abs(hinge - cur) / speed;          // degrees / (degrees per second)
                }
                float amount = (float)fAmount.GetValue(d);
                return Mathf.Max(0.9f - amount, 0f) / speed;         // BayDoor.IsOpen() is openAmount > 0.9
            }
            catch { return -1f; }
        }

        /// <summary>Call whenever the game is asked to fire the cargo station: if the door is closed this is the open command.</summary>
        public static void NoteFire(UnitCargo uc)
        {
            var d = Get(uc);
            if (d == null) return;
            if (!d.IsOpen()) T(d).lastFireT = Time.time;
        }

        /// <summary>Call every frame while a cargo station is selected: times door openings.</summary>
        public static void Observe(UnitCargo uc)
        {
            var d = Get(uc);
            if (d == null) return;
            var t = T(d);
            float now = Time.time;
            bool open = d.IsOpen();
            float p = Progress(d);
            float timer = ReadTimer(d);

            if (open)
            {
                if (t.opening)
                {
                    float dur = now - t.startT;
                    t.opening = false;
                    if (dur > 0.2f && dur < 60f)
                    {
                        string key = Key(d);
                        learnedTimes[key] = learnedTimes.TryGetValue(key, out float old) ? Mathf.Lerp(old, dur, 0.5f) : dur;
                        Plugin.Log.LogInfo($"Door {key} took {dur:F2} s to open (using {learnedTimes[key]:F2} s)");
                    }
                }
                t.lastP = p; t.haveP = true;
                return;
            }

            bool rising = t.haveP && p > t.lastP + 1e-4f;
            bool falling = t.haveP && p < t.lastP - 1e-4f;
            if (rising) t.lastIncT = now;
            t.lastP = p; t.haveP = true;

            bool cmd = timer > 0.01f || now - t.lastFireT < 0.6f || now - t.lastIncT < 0.3f;
            if (cmd) t.lastCmdT = now;

            if (!t.opening)
            {
                if (cmd && !falling) { t.opening = true; t.startT = (now - t.lastFireT < 0.6f) ? t.lastFireT : now; }
            }
            else if (falling && timer <= 0.01f) t.opening = false;                 // it is closing, not opening
            else if (now - t.lastCmdT > 1f || now - t.startT > 60f) t.opening = false; // command was abandoned
        }

        public static State Read(UnitCargo uc)
        {
            var s = new State();
            BayDoor d = Get(uc);
            if (d == null) { s.open = true; return s; } // vanilla treats a missing/destroyed door as open
            s.hasDoor = true;
            s.open = d.IsOpen();
            s.timer = ReadTimer(d);
            if (s.open) return s;

            var t = T(d);
            float est = Estimate(d);
            bool has = learnedTimes.TryGetValue(Key(d), out float learnedT);
            if (t.opening && est >= 0f) { s.remaining = est; return s; }          // live progress is the best information
            if (t.opening && has) { s.remaining = Mathf.Max(learnedT - (Time.time - t.startT), 0f); s.learned = true; return s; }
            if (has) { s.remaining = learnedT; s.learned = true; return s; }
            if (est >= 0f) { s.remaining = est; return s; }
            s.unknown = true;   // nothing to go on yet: the first opening will teach us
            return s;
        }
    }

    internal enum ReticleMode { None, CCIP, CCRP }

    internal sealed class Solution
    {
        public ReticleMode mode;
        public bool valid;
        public float time;            // Time.time when solved
        public float rel;             // CCRP: seconds from solve time until the drop command must be given
        public float tof;             // seconds from release to ground
        public Vector3 impact;        // global
        public Vector3 targetAtImpact;// global (CCRP, includes target motion)
        public Vector3 aircraftVel;
        public float doorRemaining;
        public bool doorOpen;
    }

    /// <summary>Tracks target velocity from successive "known positions" (the game does not expose it).</summary>
    internal sealed class TargetTracker
    {
        private Unit unit;
        private readonly List<KeyValuePair<float, Vector3>> samples = new List<KeyValuePair<float, Vector3>>();
        private Vector3 velocity;

        public Vector3 Update(Unit u, Vector3 pos)
        {
            if (u != unit) { unit = u; samples.Clear(); velocity = Vector3.zero; }
            float now = Time.time;
            if (samples.Count == 0 || now - samples[samples.Count - 1].Key >= 0.25f)
                samples.Add(new KeyValuePair<float, Vector3>(now, pos));
            while (samples.Count > 2 && now - samples[0].Key > 4f) samples.RemoveAt(0);
            if (samples.Count >= 2)
            {
                var a = samples[0]; var b = samples[samples.Count - 1];
                float dt = b.Key - a.Key;
                if (dt >= 0.9f)
                {
                    Vector3 v = (b.Value - a.Value) / dt;
                    v.y = 0f;
                    if (v.magnitude > 80f) v = v.normalized * 80f;
                    velocity = Vector3.Lerp(velocity, v, 0.5f);
                }
            }
            return velocity;
        }
    }

    /// <summary>
    /// Lives next to the game's HUDCargoState. Reuses the bombing HUD prefab (pipper, CCRP bar, countdown) so it matches the game's look.
    /// </summary>
    internal sealed class CargoReticle : MonoBehaviour
    {
        // ---- static wiring used by the Fire patch -------------------------------------------------
        internal static bool Bypass;
        private static CargoReticle current;

        internal static bool InterceptFire(WeaponManager wm)
        {
            var c = current;
            if (c == null || !Plugin.AutoDeploy.Value || c.aircraft == null || wm == null) return false;
            if (wm != c.aircraft.weaponManager) return false;
            if (Time.unscaledTime - c.lastTick > 0.3f) return false;
            float now = Time.unscaledTime;
            // A trigger hold is one continuous gesture: new hold = more than 0.35 s since the last intercepted press.
            if (now - c.lastTrigger > 0.35f) { c.suppress = false; c.ccrpHold = false; }

            bool ccrpNow = c.sol != null && c.sol.mode == ReticleMode.CCRP && c.sol.valid;
            // A CCRP run that glitches for a moment (target info / solver dropping out) must not turn into an instant drop.
            bool ccrpRecent = c.targetSelected && Time.time - c.lastCcrpTime < CcrpHold;
            if (!ccrpNow && !ccrpRecent && !c.suppress && !c.ccrpHold) return false;

            c.ccrpHold = true;           // once a hold has started in CCRP it never falls through to a plain drop
            c.lastTrigger = now;
            return true;
        }

        internal static bool IsLocalAircraft(Unit u)
        {
            return u != null && GameManager.GetLocalAircraft(out var local) && ReferenceEquals(local, u);
        }

        private static readonly System.Reflection.FieldInfo FWmTargets = AccessTools.Field(typeof(WeaponManager), "targetList");

        /// <summary>
        /// True while a unit is selected and auto-deploy is on, i.e. CCRP: the mod, not the player's press, decides when
        /// to drop. Read from the game's own target list so it holds even in the moment before the solver has a solution.
        /// </summary>
        internal static bool CcrpSelected(Unit u)
        {
            if (!Plugin.AutoDeploy.Value) return false;
            var c = current;
            if (c != null && c.targetSelected && Time.unscaledTime - c.lastTick < 0.5f) return true;
            var a = u as Aircraft;
            var wm = a != null ? a.weaponManager : null;
            if (wm == null || FWmTargets == null) return false;
            var list = FWmTargets.GetValue(wm) as System.Collections.ICollection;
            return list != null && list.Count > 0;
        }

        private const float CcrpHold = 1.5f;     // keep CCRP this long after the solution drops out while a target is selected
        private const float InvalidHold = 0.75f; // keep the last good solution this long when a new solve fails

        // ---- instance state -----------------------------------------------------------------------
        private Aircraft aircraft;
        private GameObject ui;
        private HUDBombingState bs;
        private Image alignmentBar, upperMarker, lowerMarker, ccipPipper, ccipLine, ccrpCircle;
        private TextMeshProUGUI dropCountdown, ccipFallTime, ccrpFallTime;

        // ---- 3D (physical HUD) state: pieces of the game's PhysicalHUDBombingState prefab ----------
        private bool uiPhysical;
        private PhysicalHUDBombingState pbs;
        private Transform p_ccrpRoot;
        private MeshRenderer p_bar, p_upper, p_lower, p_pipper, p_line;
        private TextMeshPro p_countdown, p_ccrpTime, p_ccipTime;

        private Solution sol = new Solution();
        private float lastSolve = -10f;
        private float lastTick;
        private float lastTrigger = -10f;
        private float lastAutoFire = -10f;
        private float lastDoorCmd = -10f;
        private float lastDoorRefresh = -10f;
        private bool suppress;
        private bool ccrpHold;
        private bool targetSelected;
        private float lastCcrpTime = -10f;
        private float lastValidTime = -10f;
        private bool pipHidden;
        private readonly TargetTracker tracker = new TargetTracker();
        private Vector3 pipperSmoothed;
        private bool pipperInit;

        private void OnDestroy()
        {
            if (current == this) current = null;
            if (ui != null) Destroy(ui);
        }

        private static readonly Dictionary<string, float> gateLog = new Dictionary<string, float>();
        internal static void Gate(string msg)
        {
            float now = Time.unscaledTime;
            if (gateLog.TryGetValue(msg, out float last) && now - last < 8f) return;
            gateLog[msg] = now;
            Plugin.Log.LogInfo("[diag] " + msg);
        }

        private bool EnsureUI(bool physical)
        {
            if (ui != null && uiPhysical != physical) { Destroy(ui); ui = null; }
            if (ui != null) return true;
            return physical ? EnsureUI3D() : EnsureUI2D();
        }

        private bool EnsureUI2D()
        {
            if (ui != null) return true;
            var combat = SceneSingleton<CombatHUD>.i;
            var hud = SceneSingleton<FlightHud>.i;
            if (combat == null || hud == null) { Gate($"EnsureUI: CombatHUD={(combat != null)} FlightHud={(hud != null)}"); return false; }
            var prefab = AccessTools.Field(typeof(CombatHUD), "BombingUI").GetValue(combat) as GameObject;
            if (prefab == null) { Gate("EnsureUI: CombatHUD.BombingUI prefab is null"); return false; }
            ui = Instantiate(prefab, hud.GetHUDCenter());
            ui.name = "CargoReticle";
            bs = ui.GetComponent<HUDBombingState>();
            if (bs == null) { Gate("EnsureUI: no HUDBombingState on prefab"); Destroy(ui); ui = null; return false; }
            bs.enabled = false; // we drive its widgets ourselves
            alignmentBar = Field<Image>("alignmentBar");
            upperMarker = Field<Image>("upperMarker");
            lowerMarker = Field<Image>("lowerMarker");
            ccipPipper = Field<Image>("ccipPipper");
            ccipLine = Field<Image>("ccipLine");
            ccrpCircle = Field<Image>("ccrpCircle");
            dropCountdown = Field<TextMeshProUGUI>("dropCountdown");
            ccipFallTime = Field<TextMeshProUGUI>("ccipFallTime");
            ccrpFallTime = Field<TextMeshProUGUI>("ccrpFallTime");
            uiPhysical = false;
            HideAll();
            return true;
        }

        private T Field<T>(string name) where T : class => AccessTools.Field(typeof(HUDBombingState), name).GetValue(bs) as T;

        private static void SetEnabled(Behaviour b, bool on) { if (b != null && b.enabled != on) b.enabled = on; }

        private void HideAll()
        {
            if (ui == null) return;
            if (uiPhysical) { HideAll3D(); return; }
            if (alignmentBar != null && alignmentBar.gameObject.activeSelf) alignmentBar.gameObject.SetActive(false);
            SetEnabled(dropCountdown, false); SetEnabled(ccrpFallTime, false); SetEnabled(ccrpCircle, false);
            SetEnabled(ccipPipper, false); SetEnabled(ccipLine, false); SetEnabled(ccipFallTime, false);
        }

        // ---- per-frame entry point ----------------------------------------------------------------
        public void Tick(Aircraft a, List<Unit> targetList, bool physical = false)
        {
            aircraft = a;
            if (!Plugin.Enabled.Value || !GameManager.GetLocalAircraft(out var local) || local != a)
            {
                Gate("gate: reticle disabled in config, or this HUD update is not for the local aircraft");
                HideAll(); if (current == this) current = null; return;
            }
            var ws = a.weaponManager != null ? a.weaponManager.currentWeaponStation : null;
            var uc = ws != null ? ws.GetNextCargo() : null;
            var def = uc != null ? uc.shownDefinition : null;
            var p = DropParams.Get(def);
            if (uc == null || p == null || a.radarAlt <= 5f || a.rb == null)
            {
                Gate($"gate: station={(ws != null)} nextCargo={(uc != null)} def={(def != null ? def.unitName : "null")} dropParams={(p != null)} radarAlt={a.radarAlt:F1} (needs >5) rb={(a.rb != null)}");
                HideAll(); sol.valid = false; if (current == this) current = null; return;
            }
            if (!EnsureUI(physical)) return;

            current = this;
            lastTick = Time.unscaledTime;
            var cam = SceneSingleton<CameraStateManager>.i.mainCamera;
            if (!physical) ui.transform.localPosition = Vector3.zero;

            Doors.Observe(uc);
            targetSelected = targetList != null && targetList.Count > 0;

            // Target (CCRP when something is selected and its position is known)
            Unit target = (targetList != null && targetList.Count > 0) ? targetList[0] : null;
            bool hasTarget = false;
            Vector3 tPos = default, tVel = Vector3.zero;
            if (target != null && !target.disabled && a.NetworkHQ != null && a.NetworkHQ.TryGetKnownPosition(target, out GlobalPosition kp))
            {
                tPos = kp.AsVector3();
                tVel = tracker.Update(target, tPos);
                hasTarget = true;
            }

            float interval = (sol.mode == ReticleMode.CCRP && Mathf.Abs(sol.rel - (Time.time - sol.time)) < 4f) ? 0.04f : 0.1f;
            if (Time.time - lastSolve >= interval)
            {
                lastSolve = Time.time;
                Solve(a, uc, p, hasTarget, tPos, tVel);
            }

            if (!sol.valid || (a.gearDeployed && sol.mode == ReticleMode.CCIP))
            {
                Gate($"gate: no valid solution (valid={sol.valid} mode={sol.mode} gearDeployed={a.gearDeployed})");
                HideAll(); return;
            }
            Gate($"drawing reticle: mode={sol.mode} cargo={def.unitName} physical3D={physical}");
            if (sol.mode == ReticleMode.CCRP) { if (physical) DrawCcrp3D(a, cam); else DrawCcrp(a, cam); AutoDeploy(a, uc); }
            else { if (physical) DrawCcip3D(a, cam); else DrawCcip(a, cam); }
        }

        // ---- solving ------------------------------------------------------------------------------
        private static float rttSmoothed = -1f;
        private static float lastRttSample = -10f;

        // Mirage's own measured round-trip time (seconds), smoothed so single lag spikes don't move the pipper.
        private static bool TryGetRtt(out float rtt)
        {
            rtt = 0f;
            try
            {
                var nm = NetworkManagerNuclearOption.i;
                if (nm == null) return false;
                var client = nm.Client;
                if (client == null || !client.Active || client.World == null) return false;
                double raw = client.World.Time.Rtt;
                if (double.IsNaN(raw) || double.IsInfinity(raw) || raw < 0.0) return false;
                float now = Time.unscaledTime;
                float sample = Mathf.Clamp((float)raw, 0f, 1f);
                if (rttSmoothed < 0f || now - lastRttSample > 5f) rttSmoothed = sample;
                else if (now - lastRttSample > 0.02f) rttSmoothed = Mathf.Lerp(rttSmoothed, sample, 0.1f);
                lastRttSample = now;
                rtt = rttSmoothed;
                return true;
            }
            catch { return false; }
        }

        private static float ExtraDelay()
        {
            bool host = NetworkManagerNuclearOption.i != null && NetworkManagerNuclearOption.i.Server.Active;
            if (host) return Plugin.HostExtraDelay.Value;
            if (Plugin.AutoPing.Value && TryGetRtt(out float rtt))
                return Mathf.Max(rtt * Plugin.PingFactor.Value + Plugin.ServerPollDelay.Value + Plugin.PingOffset.Value, 0f);
            return Plugin.ClientExtraDelay.Value;
        }

        private void Solve(Aircraft a, UnitCargo uc, DropParams p, bool hasTarget, Vector3 tPos, Vector3 tVel)
        {
            var s = new Solution { time = Time.time };
            var geo = ReleaseGeometry.Compute(a, uc, p);
            if (!geo.valid) { Commit(s); return; }
            var door = Doors.Read(uc);
            s.doorOpen = door.open; s.doorRemaining = door.remaining; s.aircraftVel = geo.vel;
            float lat = ExtraDelay();
            Vector3 relVel0 = geo.vel - geo.cargoDir * geo.cargoSpeed;

            Vector3 vh = geo.vel; vh.y = 0f;
            float sp = vh.magnitude;
            Vector3 u = sp > 1f ? vh / sp : Flat(a.transform.forward);
            Vector3 acPos = a.GlobalPosition().AsVector3();

            bool ccrp = hasTarget && Vector3.Dot(tPos - acPos, u) > 0.5f && tPos.y < acPos.y;
            if (ccrp)
            {
                float closingBase = sp - Vector3.Dot(tVel, u);
                float tau = Mathf.Clamp(Vector3.Dot(tPos - geo.pos, u) / Mathf.Max(sp, 1f), 0f, 200f);
                DropSim.Result r = default;
                Vector3 tp = tPos;
                for (int i = 0; i < 7; i++)
                {
                    r = DropSim.Run(p, geo.pos + geo.vel * tau, relVel0, tPos.y);
                    if (!r.ok) break;
                    tp = tPos + tVel * (tau + r.tof);
                    float resid = Vector3.Dot(tp - r.impact, u);
                    float closing = Mathf.Max(closingBase, 1f);
                    tau = Mathf.Max(tau + resid / closing, -20f);
                    if (Mathf.Abs(resid) < 0.75f) break;
                }
                if (r.ok)
                {
                    s.mode = ReticleMode.CCRP; s.valid = true;
                    s.rel = tau - geo.slideTime - lat;     // time until the drop command has to be given
                    s.tof = r.tof;
                    s.impact = r.impact;
                    s.targetAtImpact = tp;
                    Commit(s);
                    if (Plugin.DebugLog.Value) Plugin.Log.LogInfo($"CCRP rel {s.rel:F2} tof {s.tof:F1} door {door.remaining:F1} delay {lat:F3}");
                    return;
                }
            }

            // CCIP: where it lands if the drop is commanded right now (door time + slide + latency)
            float delay = door.remaining + lat + geo.slideTime;
            var ri = DropSim.Run(p, geo.pos + geo.vel * delay, relVel0, float.NaN);
            if (ri.ok)
            {
                s.mode = ReticleMode.CCIP; s.valid = true;
                s.tof = ri.tof; s.impact = ri.impact;
            }
            else Gate($"solver: CCIP simulation failed (delay {delay:F2}s, speed {geo.vel.magnitude:F0} m/s, alt {a.radarAlt:F0} m)");
            Commit(s);
        }

        // Accept a new solution, but ride out momentary dropouts instead of flickering or flipping modes.
        private void Commit(Solution s)
        {
            float now = Time.time;
            if (s.valid)
            {
                if (s.mode == ReticleMode.CCRP) lastCcrpTime = now;
                bool wasCcrp = sol != null && sol.valid && sol.mode == ReticleMode.CCRP;
                if (s.mode == ReticleMode.CCIP && wasCcrp && targetSelected && now - lastCcrpTime < CcrpHold)
                    return;                                   // CCRP glitched for a moment: keep it (rel keeps counting down)
                sol = s; lastValidTime = now;
                return;
            }
            if (sol != null && sol.valid && now - lastValidTime < InvalidHold) return;   // keep the last good solution briefly
            sol = s;
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward; }

        private string DoorText() => sol.doorOpen ? "" : $"  DOOR {sol.doorRemaining:F1}";

        // ---- drawing (same maths as HUDBombingState) ------------------------------------------------
        private void DrawCcip(Aircraft a, Camera cam)
        {
            HideCcrp();
            Vector3 target = sol.impact + sol.aircraftVel * (Time.time - sol.time);   // the "press now" point rides along with the aircraft
            if (!pipperInit) { pipperSmoothed = target; pipperInit = true; }
            pipperSmoothed = Vector3.Lerp(pipperSmoothed, target, 12f * Time.deltaTime);
            Vector3 world = pipperSmoothed + Datum.originPosition;
            float facing = Vector3.Dot((world - cam.transform.position).normalized, cam.transform.forward);
            if (pipHidden ? facing < 0.55f : facing < 0.45f)
            {
                pipHidden = true;
                SetEnabled(ccipPipper, false); SetEnabled(ccipLine, false); SetEnabled(ccipFallTime, false); return;
            }
            pipHidden = false;
            SetEnabled(ccipPipper, true); SetEnabled(ccipLine, true); SetEnabled(ccipFallTime, true);
            ccipFallTime.text = $"ToF {sol.tof:F1}{DoorText()}";

            Vector3 screen = cam.WorldToScreenPoint(world); screen.z = 0f;
            ccipPipper.transform.position = screen;
            Vector3 vv = SceneSingleton<FlightHud>.i.velocityVector.transform.position; vv.z = 0f;
            float scale = 1080f / Screen.height;
            Vector3 lhs = vv - screen;
            ccipLine.transform.position = screen + lhs.normalized * 22f / scale;
            vv -= lhs.normalized * 8f / scale;
            float len = (ccipLine.transform.position - vv).magnitude * scale;
            float z = -Mathf.Atan2(lhs.x, lhs.y) * 57.29578f;
            if (Vector3.Dot(lhs, vv - ccipLine.transform.position) < 0f) SetEnabled(ccipLine, false);
            ccipLine.transform.eulerAngles = new Vector3(0f, 0f, z);
            ccipLine.transform.localScale = new Vector3(1f, len, 1f);
        }

        private void HideCcrp()
        {
            if (alignmentBar != null && alignmentBar.gameObject.activeSelf) alignmentBar.gameObject.SetActive(false);
            SetEnabled(dropCountdown, false); SetEnabled(ccrpFallTime, false); SetEnabled(ccrpCircle, false);
        }

        private float CurrentRel() => sol.rel - (Time.time - sol.time);

        private void DrawCcrp(Aircraft a, Camera cam)
        {
            SetEnabled(ccipPipper, false); SetEnabled(ccipLine, false); SetEnabled(ccipFallTime, false);
            pipperInit = false;
            if (Vector3.Dot(cam.transform.forward, a.transform.forward) <= 0f) { HideCcrp(); return; }

            float rel = CurrentRel();
            Vector3 aircraftPos = a.GlobalPosition().AsVector3();
            Vector3 v = sol.targetAtImpact - aircraftPos;
            Vector3 v2 = v; v2.y = 0f;

            if (!alignmentBar.gameObject.activeSelf) alignmentBar.gameObject.SetActive(true);
            SetEnabled(dropCountdown, rel < 100f && rel > -10f);
            SetEnabled(ccrpFallTime, true);
            SetEnabled(ccrpCircle, true);
            dropCountdown.transform.eulerAngles = Vector3.zero;
            dropCountdown.text = $"REL {rel:F1}";
            ccrpFallTime.text = $"ToF {sol.tof:F1}{DoorText()}";

            Vector3 targetLocal = new GlobalPosition(sol.targetAtImpact).ToLocalPosition();
            float num7 = -v.y + Vector3.Project(v2, a.transform.forward).y;
            Vector3 pos = cam.WorldToScreenPoint(targetLocal + Vector3.up * num7); pos.z = 0f;
            alignmentBar.transform.position = pos;
            Vector3 pos2 = cam.WorldToScreenPoint(targetLocal + Vector3.up * num7 * 0.9f); pos2.z = 0f;
            float zr = -Mathf.Atan2(pos2.x - alignmentBar.transform.position.x, pos2.y - alignmentBar.transform.position.y) * 57.29578f + 180f;
            alignmentBar.transform.eulerAngles = new Vector3(0f, 0f, zr);

            float clamped = Mathf.Clamp(rel, -10f, 10f);
            upperMarker.transform.localPosition = new Vector3(0f, clamped * 15f, 0f);
            lowerMarker.transform.localPosition = new Vector3(0f, clamped * -15f, 0f);
            ccrpCircle.fillAmount = Mathf.Clamp01(1f - Mathf.Abs(clamped / 10f));

            var theme = ThemeManager.Active.ColorTheme;
            Color col = rel > 0f ? theme.Warning : theme.Alert;
            if (Mathf.Abs(rel) < 2f) col = theme.AllClear;
            dropCountdown.transform.localPosition = (rel > 0f ? Vector3.right : -Vector3.right) * 30f;
            dropCountdown.color = col; ccrpCircle.color = col; ccrpFallTime.color = col;
        }

        // ======================================================================================
        // 3D physical HUD support: reuse the game's PhysicalHUDBombingState prefab for its visuals
        // ======================================================================================
        private static readonly System.Reflection.FieldInfo FBombPrefab = AccessTools.Field(typeof(PhysicalHUDRoot), "physicalBombingPrefab");

        private T PField<T>(string name) where T : class => AccessTools.Field(typeof(PhysicalHUDBombingState), name).GetValue(pbs) as T;

        private bool EnsureUI3D()
        {
            var root = SceneSingleton<PhysicalHUDRoot>.i;
            if (root == null) { Gate("EnsureUI3D: PhysicalHUDRoot is null"); return false; }
            var prefab = FBombPrefab != null ? FBombPrefab.GetValue(root) as GameObject : null;
            if (prefab == null) { Gate("EnsureUI3D: PhysicalHUDRoot.physicalBombingPrefab is null"); return false; }
            Transform mount = root.HMDCenter != null ? root.HMDCenter : root.HUDCenter;
            if (mount == null) { Gate("EnsureUI3D: no HMD/HUD center to mount on"); return false; }

            ui = Instantiate(prefab, mount);
            ui.name = "CargoReticle3D";
            pbs = ui.GetComponent<PhysicalHUDBombingState>();
            if (pbs == null) { Gate("EnsureUI3D: no PhysicalHUDBombingState on prefab"); Destroy(ui); ui = null; return false; }

            p_ccrpRoot = PField<Transform>("ccrpRoot");
            p_bar = PField<MeshRenderer>("ccrpAlignmentBar");
            p_upper = PField<MeshRenderer>("upperMarker");
            p_lower = PField<MeshRenderer>("lowerMarker");
            p_pipper = PField<MeshRenderer>("ccipPipper");
            p_line = PField<MeshRenderer>("ccipFallLine");
            p_countdown = PField<TextMeshPro>("dropCountdownText");
            p_ccrpTime = PField<TextMeshPro>("ccrpFallTimeText");
            p_ccipTime = PField<TextMeshPro>("ccipFallTimeText");
            Gate($"EnsureUI3D ok: ccrpRoot={(p_ccrpRoot != null)} bar={(p_bar != null)} upper={(p_upper != null)} lower={(p_lower != null)} pipper={(p_pipper != null)} line={(p_line != null)} texts={(p_countdown != null)}/{(p_ccrpTime != null)}/{(p_ccipTime != null)}");

            try { AccessTools.Method(typeof(PhysicalHUDBombingState), "RefreshTextSizes")?.Invoke(pbs, null); } catch { }
            pbs.enabled = false;   // nothing drives it; we place its widgets ourselves
            uiPhysical = true;
            HideAll3D();
            return true;
        }

        private static void Rend(Renderer r, bool on) { if (r != null && r.enabled != on) r.enabled = on; }

        private void HideCcrp3D()
        {
            if (p_ccrpRoot != null && p_ccrpRoot.gameObject.activeSelf) p_ccrpRoot.gameObject.SetActive(false);
            if (p_bar != null && p_bar.gameObject.activeSelf) p_bar.gameObject.SetActive(false);
            SetEnabled(p_countdown, false); SetEnabled(p_ccrpTime, false);
            Rend(p_upper, false); Rend(p_lower, false);
        }

        private void HideCcip3D()
        {
            Rend(p_pipper, false); Rend(p_line, false); SetEnabled(p_ccipTime, false);
        }

        private void HideAll3D() { HideCcrp3D(); HideCcip3D(); }

        // Same maths as the game's CameraHelper.WorldToCollimatedLocal: project a world point onto the plane
        // at the collimation distance, expressed in the local frame of 'frame'.
        private static Vector3 Collimated(Camera cam, Transform frame, Vector3 world, float collim, out bool inFront)
        {
            Vector3 l = frame.InverseTransformDirection(world - cam.transform.position);
            if (l.z <= 0.001f) { inFront = false; return new Vector3(l.x * 1000f, l.y * 1000f, 0f); }
            inFront = true;
            float s = collim / l.z;
            return new Vector3(l.x * s, l.y * s, 0f);
        }

        private static void LineQuad(MeshRenderer r, Vector3 a, Vector3 b, float minLength, float thickness)
        {
            if (r == null) return;
            Vector3 d = b - a;
            float len = d.magnitude;
            if (len < minLength) { r.enabled = false; return; }
            r.enabled = true;
            var t = r.transform;
            t.localPosition = (a + b) * 0.5f;
            t.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(d.y, d.x) * 57.29578f);
            t.localScale = new Vector3(len, thickness, 1f);
        }

        private void DrawCcip3D(Aircraft a, Camera cam)
        {
            HideCcrp3D();
            var root = SceneSingleton<PhysicalHUDRoot>.i;
            var center = SceneSingleton<PhysicalHUDCenter>.i;
            if (root == null) return;
            float collim = root.CollimationDistance, czm = root.CzmRatio;

            Vector3 target = sol.impact + sol.aircraftVel * (Time.time - sol.time);
            if (!pipperInit) { pipperSmoothed = target; pipperInit = true; }
            pipperSmoothed = Vector3.Lerp(pipperSmoothed, target, 12f * Time.deltaTime);
            Vector3 world = pipperSmoothed + Datum.originPosition;
            float facing = Vector3.Dot((world - cam.transform.position).normalized, cam.transform.forward);
            if (pipHidden ? facing < 0.55f : facing < 0.45f) { pipHidden = true; HideCcip3D(); return; }
            pipHidden = false;

            // camera-centred frame at the collimation distance
            Transform frame = ui.transform;
            frame.SetPositionAndRotation(cam.transform.position + cam.transform.rotation * Vector3.forward * collim, cam.transform.rotation);

            Vector3 pip = Collimated(cam, frame, world, collim, out bool pipVisible);
            if (!pipVisible) { HideCcip3D(); return; }
            if (p_pipper == null) { Gate("DrawCcip3D: ccipPipper missing on prefab"); return; }
            Rend(p_pipper, true);
            p_pipper.transform.localPosition = pip;

            if (p_line != null)
            {
                if (!p_line.gameObject.activeSelf) p_line.gameObject.SetActive(true);
                if (center != null && center.FlightPathMarker != null)
                {
                    Vector3 fpm = Collimated(cam, frame, center.FlightPathMarker.position, collim, out bool fpmVisible);
                    if (fpmVisible) LineQuad(p_line, fpm, pip, 1f * czm, 0.15f * czm); else p_line.enabled = false;
                }
                else p_line.enabled = false;
            }

            if (p_ccipTime != null)
            {
                SetEnabled(p_ccipTime, true);
                if (PhysicalHUDRoot.CanUpdateText) p_ccipTime.text = $"ToF {sol.tof:F1}{DoorText()}";
            }
        }

        private void DrawCcrp3D(Aircraft a, Camera cam)
        {
            HideCcip3D();
            pipperInit = false;
            if (Vector3.Dot(cam.transform.forward, a.transform.forward) <= 0f) { HideCcrp3D(); return; }
            var root = SceneSingleton<PhysicalHUDRoot>.i;
            if (root == null) return;
            float collim = root.CollimationDistance;

            Quaternion camRot = cam.transform.rotation;
            Transform frame = p_ccrpRoot != null ? p_ccrpRoot : ui.transform;
            frame.SetPositionAndRotation(cam.transform.position + camRot * Vector3.forward * collim, camRot);
            if (p_ccrpRoot != null && !p_ccrpRoot.gameObject.activeSelf) p_ccrpRoot.gameObject.SetActive(true);
            if (p_bar != null && !p_bar.gameObject.activeSelf)
            {
                p_bar.gameObject.SetActive(true);
                SetEnabled(p_countdown, true); SetEnabled(p_ccrpTime, true);
                Rend(p_upper, true); Rend(p_lower, true);
            }
            if (p_bar == null) return;

            float rel = CurrentRel();
            Vector3 aircraftPos = a.GlobalPosition().AsVector3();
            Vector3 v = sol.targetAtImpact - aircraftPos;
            Vector3 v2 = v; v2.y = 0f;
            float vert = -v.y + Vector3.Project(v2, a.transform.forward).y;
            Vector3 targetLocal = new GlobalPosition(sol.targetAtImpact).ToLocalPosition();

            Vector3 barPos = Collimated(cam, frame, targetLocal + Vector3.up * vert, collim, out _);
            p_bar.transform.localPosition = barPos;
            Vector3 p2 = Collimated(cam, frame, targetLocal + Vector3.up * vert * 0.9f, collim, out _);
            float zr = -Mathf.Atan2(p2.x - barPos.x, p2.y - barPos.y) * 57.29578f + 180f;
            p_bar.transform.localEulerAngles = new Vector3(0f, 0f, zr);

            float clamped = Mathf.Clamp(rel, -10f, 10f);
            Quaternion q = Quaternion.Euler(0f, 0f, zr);
            if (p_upper != null)
            {
                p_upper.transform.localPosition = barPos + q * new Vector3(0f, clamped * 1.5f, -0.01f);
                p_upper.transform.localEulerAngles = new Vector3(0f, 0f, zr);
            }
            if (p_lower != null)
            {
                p_lower.transform.localPosition = barPos + q * new Vector3(0f, clamped * -1.5f, -0.01f);
                p_lower.transform.localEulerAngles = new Vector3(0f, 0f, (zr + 180f) % 360f);
            }

            if (p_countdown != null)
            {
                SetEnabled(p_countdown, rel < 100f && rel > -10f);
                if (PhysicalHUDRoot.CanUpdateText) p_countdown.text = $"REL {rel:F1}";
                p_countdown.transform.rotation = camRot;
            }
            if (p_ccrpTime != null)
            {
                SetEnabled(p_ccrpTime, true);
                if (PhysicalHUDRoot.CanUpdateText) p_ccrpTime.text = $"ToF {sol.tof:F1}{DoorText()}";
                p_ccrpTime.transform.rotation = camRot;
            }

            var theme = ThemeManager.Active.ColorTheme;
            Color col = rel > 0f ? theme.Warning : theme.Alert;
            if (Mathf.Abs(rel) < 2f) col = theme.AllClear;
            if (p_countdown != null) p_countdown.color = col;
            if (p_ccrpTime != null) p_ccrpTime.color = col;
        }

        // ---- auto deploy (CCRP only, no alignment check) ---------------------------------------------
        private void AutoDeploy(Aircraft a, UnitCargo uc)
        {
            if (!Plugin.AutoDeploy.Value) return;
            float now = Time.unscaledTime;
            bool held = now - lastTrigger < 0.15f;
            if (!held) { if (now - lastTrigger > 0.35f) suppress = false; return; }
            if (suppress) return;

            var door = Doors.Read(uc);
            float rel = CurrentRel();

            if (!door.open)
            {
                // Doors must be fully open by the time rel hits 0, so start opening early enough.
                // (A door we have never timed opens right away, so we learn how long it takes.)
                if ((door.unknown || rel <= door.remaining + Plugin.DoorOpenMargin.Value) && now - lastDoorCmd > 1f)
                {
                    lastDoorCmd = now;
                    CallFire(a);   // with the door closed UnitCargo.Fire only opens it (and tells the server)
                }
                return;
            }

            if (door.timer < 1f && rel > 0f && now - lastDoorRefresh > 1.5f)
            {
                lastDoorRefresh = now;
                uc.SpringOpenBayDoors();   // keep the door from timing out while waiting
            }

            if (rel <= 0f && rel > -Plugin.LateWindow.Value && now - lastAutoFire > 2.5f)
            {
                lastAutoFire = now;
                suppress = true;           // one drop per trigger hold
                CallFire(a);
            }
        }

        private static void CallFire(Aircraft a)
        {
            Bypass = true;
            try { a.weaponManager.Fire(); }
            finally { Bypass = false; }
        }
    }
}
