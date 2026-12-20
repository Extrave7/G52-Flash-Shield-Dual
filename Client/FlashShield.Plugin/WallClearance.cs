using UnityEngine;

namespace FlashShield.Plugin;

// One per local first-person rig. Both model poses must be absolute, before the wall offset.
internal sealed class WallClearance
{
    internal float Pull { get; private set; }
    private const float Radius = .055f, Gap = .015f, MaxSide = .16f;
    private int frame = -1;
    private bool applying, cached, reset;
    private State previous, current;
    private Vector3 lastEye, lastShield, lastProp, lastCenter, solvedShield, solvedProp;
    private Quaternion lastBody, lastShieldRotation, lastPropRotation, lastRotation;
    private readonly RaycastHit[] hits = new RaycastHit[8];

    private struct State
    {
        internal float Back, Side, BackHold, SideHold, Direction, ReverseTime, ClearTime;
    }

    // Solve the three contacts as bounds, not successive pushes on mutable geometry.
    // Opposite side contacts cancel instead of alternating priority by hit order.
    private struct Contacts
    {
        internal float Back, Left, Right;
        internal void Add(Vector3 normal, Vector3 forward, Vector3 right, float depth, float limit)
        {
            float b = Mathf.Max(0, -Vector3.Dot(normal,forward));
            float x = Vector3.Dot(normal,right);
            float denom = b*b + .25f*x*x;
            if (denom < .01f || depth <= 0) return;
            float pull = Mathf.Min(limit,depth*b/denom);
            Back = Mathf.Max(Back,pull);
            if (Mathf.Abs(x) < .1f) return;
            float side = Mathf.Clamp((depth-pull*b)/x,-MaxSide,MaxSide);
            Right = Mathf.Max(Right,side);
            Left = Mathf.Max(Left,-side);
        }
    }

    private void Lane(ref Contacts contacts, Vector3 eye, Vector3 halfAxis, Vector3 target,
        Vector3 forward, Vector3 right, int mask, float limit, bool overlap)
    {
        float length = target.magnitude;
        if (length < .025f || length > 2.5f) return;
        var direction = target/length;
        // A sweep starting inside a collider gives no useful entry normal. Rewind on
        // the same line until clear, measuring the remaining travel from that new start.
        // This is a recovery path only; the normal path has exactly three sweeps.
        if (overlap)
        {
            float rewind = .12f;
            for (;;)
            {
                var start = eye - direction*rewind;
                if (!Physics.CheckCapsule(start-halfAxis,start+halfAxis,Radius,mask,QueryTriggerInteraction.Ignore))
                {
                    eye = start;
                    length += rewind;
                    break;
                }
                if (rewind >= .96f) return;
                rewind *= 2;
            }
        }
        int count = Physics.CapsuleCastNonAlloc(eye-halfAxis,eye+halfAxis,Radius,direction,hits,
            length+.03f,mask,QueryTriggerInteraction.Ignore);
        float nearest = length+.031f;
        Vector3 normal = default;
        for (int i=0; i<count; i++)
        {
            var h = hits[i];
            if (h.distance >= nearest || Mathf.Abs(h.normal.y) > .72f || Vector3.Dot(h.normal,direction) >= -.01f) continue;
            nearest = h.distance;
            normal = h.normal;
        }
        if (nearest <= length+.03f)
            contacts.Add(normal,forward,right,(length-nearest)*-Vector3.Dot(normal,direction)+Gap,limit);
    }

    // Hold brief losses of contact at seams, not sustained motion. Minor fluctuations
    // stay in the clearance margin. Fast attack never leaves more than 12 mm of lag.
    private static float Filter(float start, float target, ref float hold, float dt, bool reset)
    {
        bool held = Mathf.Abs(target) > .0005f;
        if (held) hold = .06f;
        else if (hold > 0)
        {
            hold = Mathf.Max(0,hold-dt);
            if (hold > 0) return start;
        }
        if (reset) return target;
        float diff = target-start;
        bool closing = Mathf.Abs(target) > Mathf.Abs(start) || target*start < 0;
        if (held && Mathf.Abs(diff) < (closing ? .003f : .012f)) return start;
        float lag = diff*Mathf.Exp(-(closing ? 58f : 15f)*dt);
        if (closing) lag = Mathf.Clamp(lag,-.012f,.012f);
        return Mathf.Abs(lag) < .0005f ? target : target-lag;
    }

    // Use actual animated extents only for the hard near-clip constraint.
    private static float Room(Vector3 center, Quaternion rotation, Vector3 half, Vector3 forward)
    {
        var f = Quaternion.Inverse(rotation) * forward;
        float extent = Mathf.Abs(f.x)*half.x + Mathf.Abs(f.y)*half.y + Mathf.Abs(f.z)*half.z;
        return Mathf.Max(0,Vector3.Dot(center,forward)-extent-.075f);
    }

    internal void Apply(Vector3 eye, Quaternion body, Transform shield, Transform pistol) =>
        Apply(eye,body,shield,pistol,shield.position,shield.rotation);

    // World-space, low-frequency shield pose: retain lean/aim, omit idle and step bob.
    internal void Apply(Vector3 eye, Quaternion body, Transform shield, Transform pistol,
        Vector3 referenceCenter, Quaternion referenceRotation)
    {
        if (applying) return;
        applying = true;
        try { Solve(eye,body,shield,pistol,referenceCenter,referenceRotation); }
        finally { applying = false; }
    }

    private void Solve(Vector3 eye, Quaternion body, Transform shield, Transform pistol,
        Vector3 center, Quaternion rotation)
    {
        int now = Time.frameCount;
        if (now != frame)
        {
            // LateUpdate and extra cameras use the same previous frame, even on a cache miss.
            reset = frame < 0 || now != frame+1;
            previous = reset ? default : current;
            cached = false;
            frame = now;
        }
        var s = shield.position;
        var sr = shield.rotation;
        var p = pistol.position;
        var pr = pistol.rotation;
        if (cached && eye.Equals(lastEye) && body.Equals(lastBody) && s.Equals(lastShield) &&
            sr.Equals(lastShieldRotation) && p.Equals(lastProp) && pr.Equals(lastPropRotation) &&
            center.Equals(lastCenter) && rotation.Equals(lastRotation))
        {
            shield.position = solvedShield;
            pistol.position = solvedProp;
            return;
        }
        var f = body*Vector3.forward;
        var right = body*Vector3.right;
        float shieldRoom = Room(s-eye+sr*new Vector3(0,0,.008f),sr,new Vector3(.346f,.547f,.084f),f);
        float propRoom = Room(p-eye+pr*new Vector3(0,0,.075f),pr,new Vector3(.035f,.11f,.13f),f);
        float limit = Mathf.Max(shieldRoom,propRoom);
        int mask = LayersMaskController.HighPolyWithTerrainMask | (1 << LayersMaskController.DoorLayer);
        var halfAxis = rotation*new Vector3(0,.49f,0);
        bool overlap = Physics.CheckCapsule(eye-halfAxis,eye+halfAxis,Radius,mask,QueryTriggerInteraction.Ignore);
        var contacts = new Contacts();
        // Three parallel columns in shield space. The outer lane on the prop side
        // also envelopes a protruding prop; it is not a fourth independent probe.
        var middle = center-eye + rotation*new Vector3(0,0,.037f);
        var across = rotation*Vector3.right;
        var front = rotation*Vector3.forward;
        // Endpoint + capsule radius = .212 m; leave clearance for the .205 m front extent.
        var tip = p-eye + pr*new Vector3(0,.055f,.157f) - middle;
        float x = Vector3.Dot(tip,across);
        float z = Mathf.Max(0,Vector3.Dot(tip,front));
        var left = middle - across*.29f;
        var outer = middle + across*.29f;
        if (x >= 0) outer += across*Mathf.Max(0,x-.29f) + front*z;
        else left += front*z - across*Mathf.Max(0,-x-.29f);
        Lane(ref contacts,eye,halfAxis,left,f,right,mask,limit,overlap);
        Lane(ref contacts,eye,halfAxis,middle,f,right,mask,limit,overlap);
        Lane(ref contacts,eye,halfAxis,outer,f,right,mask,limit,overlap);

        current = previous;
        float dt = Mathf.Clamp(Time.deltaTime,0,.1f);
        // A new sign must persist for 100 ms before taking over. During contention
        // shorten the reach, rather than snapping across the screen between two props.
        float side = contacts.Right-contacts.Left;
        float opposed = Mathf.Min(contacts.Left,contacts.Right);
        if (opposed > .006f)
        {
            contacts.Back = Mathf.Max(contacts.Back,opposed*.85f);
            side *= .35f;
        }
        if (Mathf.Abs(side)<.006f)
        {
            side=0;
            current.ClearTime+=dt;
            current.ReverseTime=0;
            if(current.ClearTime>=.10f) current.Direction=0;
        }
        else
        {
            current.ClearTime=0;
            if (side*previous.Direction<0)
            {
                current.ReverseTime+=dt;
                if(current.ReverseTime<.10f)
                {
                    contacts.Back=Mathf.Max(contacts.Back,Mathf.Abs(side)*.8f);
                    side=0;
                }
            }
            if(side!=0) { current.Direction=side>0?1:-1; current.ReverseTime=0; }
        }
        current.Back = Mathf.Min(limit,Filter(previous.Back,contacts.Back,ref current.BackHold,dt,reset));
        float next = Filter(previous.Side,side,ref current.SideHold,dt,reset);
        current.Side = reset ? next : previous.Side + Mathf.Clamp(next-previous.Side,-dt*1.35f,dt*1.35f);
        Pull = current.Back;
        var lateral = right*current.Side;
        solvedShield = s + (lateral-f*Mathf.Min(Pull,shieldRoom));
        solvedProp = p + (lateral-f*Mathf.Min(Pull,propRoom));
        lastEye = eye; lastBody = body;
        lastShield = s; lastShieldRotation = sr;
        lastProp = p; lastPropRotation = pr;
        lastCenter = center; lastRotation = rotation;
        cached = true;
        shield.position = solvedShield;
        pistol.position = solvedProp;
    }
}
