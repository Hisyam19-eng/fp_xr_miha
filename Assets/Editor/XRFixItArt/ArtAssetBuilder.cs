#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace XRFixIt.EditorArt
{
    /// <summary>Creates self-contained, low-poly prototype assets without modifying any scene.</summary>
    public static class ArtAssetBuilder
    {
        const string Root = "Assets/Art/XRFixIt_Prototype";

        [MenuItem("Tools/XR FixIt/Create 3D Art Prototypes")]
        public static void Build()
        {
            if (AssetDatabase.IsValidFolder(Root))
            {
                EditorUtility.DisplayDialog("XR FixIt", "Folder aset sudah ada. Hapus atau pindahkan folder tersebut jika ingin membuat ulang: " + Root, "OK");
                return;
            }
            AssetDatabase.CreateFolder("Assets/Art", "XRFixIt_Prototype");
            foreach (string name in new[] { "Materials", "Prefabs", "Animations" }) AssetDatabase.CreateFolder(Root, name);
            var skin = Mat("Skin", new Color(.72f,.46f,.32f));
            var hair = Mat("Hair", new Color(.08f,.055f,.05f));
            var shirt = Mat("Shirt", new Color(.23f,.47f,.55f));
            var pants = Mat("Pants", new Color(.12f,.16f,.21f));
            var dark = Mat("DarkPlastic", new Color(.09f,.10f,.12f));
            var green = Mat("CircuitBoard", new Color(.07f,.32f,.20f));
            var gold = Mat("Contacts", new Color(.75f,.57f,.18f));
            var pale = Mat("Syringe", new Color(.78f,.82f,.82f));
            var blue = Mat("Accent", new Color(.14f,.38f,.72f));
            var wood = Mat("Wood", new Color(.49f,.30f,.17f));
            var oldPaste = Mat("OldPaste", new Color(.35f,.34f,.31f));
            var freshPaste = Mat("FreshPaste", new Color(.72f,.73f,.74f));
            BuildClient(skin, hair, shirt, pants, dark);
            var battery = New("Spare_Battery");
            Part(battery.transform,"BatteryBody",PrimitiveType.Cube,new Vector3(0,.012f,0),new Vector3(.20f,.024f,.065f),dark);
            Part(battery.transform,"Label",PrimitiveType.Cube,new Vector3(0,.0245f,0),new Vector3(.12f,.001f,.04f),pale);
            Save(battery);
            var ram = New("Spare_RAM");
            Part(ram.transform,"PCB",PrimitiveType.Cube,new Vector3(0,.001f,0),new Vector3(.0696f,.002f,.030f),green);
            Part(ram.transform,"Contacts",PrimitiveType.Cube,new Vector3(0,.0025f,-.013f),new Vector3(.061f,.001f,.004f),gold);
            for(int i=0;i<4;i++) Part(ram.transform,"Chip"+i,PrimitiveType.Cube,new Vector3(-.025f+i*.017f,.0028f,0),new Vector3(.012f,.002f,.012f),dark);
            Save(ram);
            var syringe = New("Thermal_Paste_Syringe");
            Part(syringe.transform,"Barrel",PrimitiveType.Cylinder,new Vector3(0,.045f,0),new Vector3(.018f,.030f,.018f),pale);
            Part(syringe.transform,"Plunger",PrimitiveType.Cylinder,new Vector3(0,.085f,0),new Vector3(.009f,.014f,.009f),blue);
            Part(syringe.transform,"Cap",PrimitiveType.Cylinder,new Vector3(0,.011f,0),new Vector3(.007f,.009f,.007f),blue);
            Save(syringe);
            var old = New("ThermalPaste_Old");
            Part(old.transform,"Paste",PrimitiveType.Sphere,new Vector3(0,.0005f,0),new Vector3(.015f,.001f,.012f),oldPaste); Save(old);
            var fresh = New("ThermalPaste_Fresh");
            Part(fresh.transform,"Paste",PrimitiveType.Sphere,new Vector3(0,.001f,0),new Vector3(.009f,.002f,.009f),freshPaste); Save(fresh);
            var box = New("Storage_Box");
            Part(box.transform,"Base",PrimitiveType.Cube,new Vector3(0,.005f,0),new Vector3(.28f,.01f,.18f),wood);
            Part(box.transform,"Back",PrimitiveType.Cube,new Vector3(0,.045f,.085f),new Vector3(.28f,.08f,.01f),wood);
            Part(box.transform,"Front",PrimitiveType.Cube,new Vector3(0,.045f,-.085f),new Vector3(.28f,.08f,.01f),wood);
            Part(box.transform,"Left",PrimitiveType.Cube,new Vector3(-.135f,.045f,0),new Vector3(.01f,.08f,.16f),wood);
            Part(box.transform,"Right",PrimitiveType.Cube,new Vector3(.135f,.045f,0),new Vector3(.01f,.08f,.16f),wood); Save(box);
            BuildDoor("Room_Door_Prototype", .82f, 2f, .04f, wood, dark);
            BuildDoor("Cabinet_Door_Prototype", .45f, 1.5f, .025f, wood, dark);
            AssetDatabase.SaveAssets(); AssetDatabase.Refresh();
            EditorUtility.DisplayDialog("XR FixIt", "Prefab dan animasi dibuat di " + Root + ". Ini aset prototipe terpisah; scene utama tidak diubah.", "OK");
        }

        static Material Mat(string name, Color color)
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var mat = new Material(shader) { name = name, color = color };
            AssetDatabase.CreateAsset(mat, Root + "/Materials/" + name + ".mat"); return mat;
        }
        static GameObject New(string name) => new GameObject(name);
        static Transform Node(Transform parent, string name, Vector3 local)
        { var go = New(name); go.transform.SetParent(parent, false); go.transform.localPosition = local; return go.transform; }
        static void Part(Transform parent, string name, PrimitiveType type, Vector3 pos, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(type); go.name = name; go.transform.SetParent(parent, false);
            go.transform.localPosition = pos; go.transform.localScale = scale;
            Object.DestroyImmediate(go.GetComponent<Collider>()); go.GetComponent<Renderer>().sharedMaterial = mat;
        }
        static void Save(GameObject go)
        { PrefabUtility.SaveAsPrefabAsset(go, Root + "/Prefabs/" + go.name + ".prefab"); Object.DestroyImmediate(go); }
        static void BuildClient(Material skin, Material hair, Material shirt, Material pants, Material shoes)
        {
            var npc = New("Client_NPC_Prototype");
            var body = Node(npc.transform,"Body",new Vector3(0,.92f,0));
            Part(body,"Torso",PrimitiveType.Cube,new Vector3(0,.25f,0),new Vector3(.42f,.55f,.22f),shirt);
            var head = Node(body,"Head",new Vector3(0,.66f,0));
            Part(head,"Face",PrimitiveType.Sphere,Vector3.zero,new Vector3(.25f,.30f,.24f),skin);
            Part(head,"Hair",PrimitiveType.Sphere,new Vector3(0,.09f,-.015f),new Vector3(.26f,.15f,.25f),hair);
            Part(head,"EyeL",PrimitiveType.Sphere,new Vector3(-.052f,.015f,.113f),Vector3.one*.018f,shoes);
            Part(head,"EyeR",PrimitiveType.Sphere,new Vector3(.052f,.015f,.113f),Vector3.one*.018f,shoes);
            foreach (int side in new[] {-1,1})
            {
                string suffix = side < 0 ? "L" : "R";
                var arm = Node(body,"Arm"+suffix,new Vector3(side*.25f,.48f,0));
                Part(arm,"Sleeve",PrimitiveType.Cube,new Vector3(0,-.13f,0),new Vector3(.12f,.27f,.13f),shirt);
                Part(arm,"Hand",PrimitiveType.Sphere,new Vector3(0,-.32f,0),new Vector3(.10f,.13f,.10f),skin);
                var leg = Node(npc.transform,"Leg"+suffix,new Vector3(side*.105f,.91f,0));
                Part(leg,"Trousers",PrimitiveType.Cube,new Vector3(0,-.40f,0),new Vector3(.16f,.80f,.18f),pants);
                Part(leg,"Shoe",PrimitiveType.Cube,new Vector3(0,-.85f,.045f),new Vector3(.17f,.10f,.28f),shoes);
            }
            var animator = npc.AddComponent<Animator>();
            var controller = AnimatorController.CreateAnimatorControllerAtPath(Root + "/Animations/Client.controller");
            AddState(controller,"Idle", "Body", "m_LocalPosition.y", new[]{.92f,.93f,.92f}, true);
            AddState(controller,"Knock", "Body/ArmR", "localEulerAnglesRaw.x", new[]{-70f,-95f,-70f,-95f,-70f}, true);
            AddState(controller,"Talk", "Body/Head", "localEulerAnglesRaw.z", new[]{0f,4f,0f,-4f,0f}, true);
            AddState(controller,"HandOver", "Body/ArmR", "localEulerAnglesRaw.x", new[]{0f,-70f,-70f,0f}, false);
            AddState(controller,"Receive", "Body/ArmL", "localEulerAnglesRaw.x", new[]{0f,-65f,-65f,0f}, false);
            animator.runtimeAnimatorController = controller; Save(npc);
        }
        static void AddState(AnimatorController controller,string name,string path,string property,float[] values,bool loop)
        {
            var clip = new AnimationClip { name = name, frameRate = 30 };
            var keys = new Keyframe[values.Length]; for(int i=0;i<values.Length;i++) keys[i]=new Keyframe(i*.3f,values[i]);
            clip.SetCurve(path,typeof(Transform),property,new AnimationCurve(keys));
            var settings = AnimationUtility.GetAnimationClipSettings(clip); settings.loopTime=loop; AnimationUtility.SetAnimationClipSettings(clip,settings);
            AssetDatabase.CreateAsset(clip,Root+"/Animations/"+controller.name+"_"+name+".anim");
            controller.AddMotion(clip);
        }
        static void BuildDoor(string name,float width,float height,float depth,Material wood,Material knob)
        {
            var door = New(name); var hinge = Node(door.transform,"Hinge",Vector3.zero);
            Part(hinge,"Panel",PrimitiveType.Cube,new Vector3(width/2,height/2,0),new Vector3(width,height,depth),wood);
            Part(hinge,"Handle",PrimitiveType.Sphere,new Vector3(width*.9f,height*.5f,-depth*.7f),Vector3.one*.035f,knob);
            var controller = AnimatorController.CreateAnimatorControllerAtPath(Root+"/Animations/"+name+".controller");
            AddState(controller,"Closed","Hinge","localEulerAnglesRaw.y",new[]{0f,0f},false);
            AddState(controller,"Open","Hinge","localEulerAnglesRaw.y",new[]{0f,-90f},false);
            AddState(controller,"Close","Hinge","localEulerAnglesRaw.y",new[]{-90f,0f},false);
            door.AddComponent<Animator>().runtimeAnimatorController=controller; Save(door);
        }
    }
}
#endif
