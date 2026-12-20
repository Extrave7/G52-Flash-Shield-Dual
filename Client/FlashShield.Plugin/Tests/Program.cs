using EFT.InventoryLogic;
using FlashShield;
using FlashShield.Plugin;

var path = args[0];
var bank = new MovementBank(Directory.GetFiles(path, "*.wav"));
var count = 0;
foreach (var gait in Enum.GetValues<Gait>())
foreach (var name in bank.Clips(gait))
{
    var pcm = Wav.Decode(Path.Combine(path, name));
    if (pcm.Any(s => s < -1 || s > 1) || !pcm.Any(s => s != 0)) throw new InvalidDataException(name);
    var adjusted = Wav.DecodeMovement(Path.Combine(path, name));
    if (adjusted.Length > pcm.Length || adjusted.Length < 384 || adjusted.Any(x => !float.IsFinite(x) || Math.Abs(x) > .33001f)
        || adjusted.Average(x => x*x) < .000001) throw new InvalidDataException("Invalid playback: " + name);
    float threshold = adjusted.Max(x => Math.Abs(x)) * .2f;
    if (Array.FindIndex(adjusted, x => Math.Abs(x) >= threshold) > 384 ||
        adjusted.Length < pcm.Length && adjusted[0] != 0) throw new InvalidDataException("Late onset/click: " + name);
    count++;
}
if (count != 75) throw new InvalidDataException("Audio count " + count);
var audioRoot=Path.GetFullPath(Path.Combine(path,"../../.."));
foreach (string room in new[]{"室内","室外"})
for (int i=1;i<=3;i++)
{
    var file=Path.Combine(audioRoot,"处理后",room+i+".wav");
    var shot=ActionPcm.Shot(file);
    var bytes=File.ReadAllBytes(file);
    int offset=bytes.AsSpan().IndexOf("data"u8)+8;
    if (offset<8 || shot.Channels!=2 || shot.Frequency!=44100 || shot.Frames*4!=BitConverter.ToInt32(bytes,offset-4))
        throw new Exception("Stereo WAV layout: "+file);
    for (int j=0;j<shot.Samples.Length;j++)
        if (shot.Samples[j]!=BitConverter.ToInt16(bytes,offset+2*j)/32768f) throw new Exception("Edited mix changed: "+file);
}
foreach (string name in new[]{ActionPcm.Trigger+"01",ActionPcm.Trigger+"02",ActionPcm.Burst+"01",ActionPcm.Burst+"02",ActionPcm.Charge,ActionPcm.Ready})
    CheckAudio(Path.Combine(audioRoot,"G52/03_Audio/WAV/FlashShield/Flash",name+".wav"));
foreach (string group in new[]{"Missed","BodyFlesh"})
for (int i=1;i<=3;i++)
    CheckAudio(Path.Combine(audioRoot,"G52/03_Audio/WAV/FlashShield/Melee",ActionPcm.Melee+group+"_0"+i+".wav"));
static void CheckAudio(string file)
{
    var data=ActionPcm.Decode(file);
    if (data.Any(x=>!float.IsFinite(x) || Math.Abs(x)>1) || data.Take(300).Max(Math.Abs)<.08f)
        throw new Exception("Action audio: "+file);
}
static double TestGain(double frequency)
{
    var samples=Enumerable.Range(0,48000).Select(i=>(float)(.05*Math.Sin(2*Math.PI*i*frequency/48000))).ToArray();
    Wav.BoostRun(samples);
    return 10*Math.Log10(samples.Average(x=>x*x)/.00125);
}
if (TestGain(80)<6 || TestGain(3000)>1.5) throw new Exception("Run EQ");
Console.WriteLine($"Action WAV x18, exact stereo USP45 x6, run EQ 80Hz={TestGain(80):F2}dB 3kHz={TestGain(3000):F2}dB");
MovementTests.Run(bank);
StepDelayTests.Run();
SelectionTests.Run();
GuardMotionTests.Run();
BashTests.Run();
FlashTests.Run();
var shield = new Item("A", true);
var shield2 = new Item("B", true);
var ordinary = new Item("C", false);
var parent = new InventoryEquipment();
var a = new Slot("FirstPrimaryWeapon", parent);
var b = new Slot("SecondPrimaryWeapon", parent);
var h = new Slot("Holster", parent);
parent.Slots = [a, b, h];
int n = 0;
void Expect(Slot target, Item item, bool ok)
{
    if (SlotPolicy.Allows(target, item) != ok) throw new Exception($"Failed {target.ID} {item.Id}: expected {ok}");
    n++;
}
Expect(h, shield, false);
Expect(h, ordinary, true);
foreach ((var x,var y) in new[] {(a,b),(b,a)})
{
    Expect(x, shield, true);
    h.ContainedItem = ordinary;
    Expect(x, shield, false);
    h.ContainedItem = null;
    x.ContainedItem = shield;
    Expect(y, shield2, false);
    Expect(y, shield, true);
    Expect(y, new Item("A", true), true);
    Expect(y, ordinary, true);
    Expect(h, ordinary, false);
    Expect(new Slot("Pockets", parent), shield2, true);
    x.ContainedItem = null;
}
void Check(bool ok, string why) { if (!ok) throw new Exception(why); }
var z = System.Numerics.Vector3.UnitZ;
var center = new System.Numerics.Vector3(.045f,.297f,-.54f);
Check(ShieldMesh.Trace(center,z,10,out var pane) == Surface.Glass && pane.Z > 0, "glass center");
Check(ShieldMesh.Trace(new(.12f,-.22f,-.54f),z,10,out _) == Surface.Body, "panel");
Check(ShieldMesh.Trace(new(.5f,0,-.54f),z,10,out _) == Surface.Miss, "outside");
Check(ShieldMesh.Trace(center,-z,10,out _) == Surface.Miss, "rear");
Check(ShieldMesh.Trace(center,z,.2f,out _) == Surface.Miss, "origin inside");
Check(ShieldMesh.Trace(center,z,float.NaN,out _) == Surface.Miss, "bad origin");
// In the animated coordinate frame, project the model centreline and upper torso samples
// back into the actual mesh for each configurable roll. This tests static end poses, not the live animator.
foreach (int degrees in new[] {60,65,70})
{
    var inverse = System.Numerics.Quaternion.CreateFromAxisAngle(z, degrees * MathF.PI / 180);
    Surface Probe(float x, float y) => ShieldMesh.Trace(new System.Numerics.Vector3(-.223f,.297f,-.515f) +
        System.Numerics.Vector3.Transform(new(x,y+.065f,0), inverse),z,10,out _);
    Check(Probe(0,0) == Surface.Miss, "centreline " + degrees);
    Check(Probe(0,-.15f) != Surface.Miss, "upper chest " + degrees);
    Check(Probe(-.14f,-.21f) != Surface.Miss && Probe(.14f,-.21f) != Surface.Miss, "chest width " + degrees);
}
// Back mount, including both extreme pack offsets. Trace in shield space, not in camera space.
int rearCases = 0;
foreach (float pack in new[]{0f,.04f,.1f,.26f})
foreach (float yaw in new[]{0f,.42f,1.5708f,3.14159f})
{
    var torso = System.Numerics.Quaternion.CreateFromYawPitchRoll(yaw,.12f,-.2f);
    var turn = torso * System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, MathF.PI);
    var inv = System.Numerics.Quaternion.Inverse(turn);
    System.Numerics.Vector3 World(System.Numerics.Vector3 v) => System.Numerics.Vector3.Transform(v,torso);
    System.Numerics.Vector3 Local(System.Numerics.Vector3 v) => System.Numerics.Vector3.Transform(v,inv);
    var mount = World(new(.02816902f,-.2546244f,-.3193897f-pack));
    Surface Cast(float x,float y,float distance=10,bool front=false) => ShieldMesh.Trace(Local(World(new(x,y,0))-mount),Local(World(front?z:-z)),distance,out _);
    Check(Cast(.02816902f,-.40f)==Surface.Body, "rear centre");
    Check(Cast(0,.042f)==Surface.Glass, "rear window");
    Check(Cast(.40f,-.31f)==Surface.Miss && Cast(-.34f,-.31f)==Surface.Miss,"rear lateral bounds");
    Check(Cast(0,.32f)==Surface.Miss && Cast(0,-.83f)==Surface.Miss,"rear vertical bounds");
    Check(Cast(0,-.30f,.12f)==Surface.Miss && Cast(0,-.30f,10,true)==Surface.Miss,"rear segment/direction");
    rearCases += 8;
}
Check(!G52.Covers(Carry.Back,Region.Head,true) && !G52.Covers(Carry.Back,Region.Leg,true) && G52.Covers(Carry.Back,Region.Chest,true),"rear body filter");
Console.WriteLine($"Passed: {count} raw and adjusted WAV decodes, {n} SlotPolicy cases, 6 base, 12 tilted and {rearCases} rear mesh casts.");

namespace EFT.InventoryLogic
{
    enum EquipmentSlot { FirstPrimaryWeapon, SecondPrimaryWeapon, Holster }
    class Item(string id, bool shield)
    {
        internal string Id => id;
        internal bool Shield => shield;
    }
    class InventoryEquipment : Item { public InventoryEquipment() : base("equipment", false) {} internal Slot[] Slots = []; }
    class Slot(string id, Item parent) { internal string ID => id; internal Item ParentItem => parent; internal Item? ContainedItem; }
}
namespace FlashShield.Plugin
{
    static class Plugin
    {
        internal static bool Stunned(EFT.Player player) => player.Stunned;
        internal static bool IsG52(Item item) => item.Shield;
        internal static Item? Equipped(EFT.Player player) => player.Primary;
        internal static bool IsDedicated(Item item) => item.Shield;
    }
}
