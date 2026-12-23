using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;

// Just enough of Unity's object model to run plugins without the engine. Weave points the bodiless members of
// Unity's reference assemblies at the static methods here (UnityEngine_<Type>.<Method>, instance first).
// Members without a fake return default.
namespace FakeUnity
{
    public static class World
    {
        sealed class State { public string Name = ""; public bool Dead; public GameObject Owner; public List<Component> Components = new List<Component>(); public Vector3 Position; public Quaternion Rotation; public Transform Transform; }
        static readonly ConditionalWeakTable<Object, State> States = new ConditionalWeakTable<Object, State>();
        static State Of(Object o) => States.GetOrCreateValue(o);

        /// <summary>Every GameObject that Instantiate has created, in order.</summary>
        public static readonly List<GameObject> Spawned = new List<GameObject>();
        public static readonly Dictionary<string, GameObject> ResourceFolder = new Dictionary<string, GameObject>();
        public static Func<string, GameObject> BundleContents;
        /// <summary>Only plugin components get their Unity messages; the game's own need a running level.</summary>
        public static Func<Type, bool> GetsMessages = t => false;
        public static System.Random Random = new System.Random(1);

        public static string NameOf(Object o) => Of(o).Name;
        public static void SetName(Object o, string name) => Of(o).Name = name;
        public static bool Alive(Object o) => !ReferenceEquals(o, null) && !Of(o).Dead;
        public static GameObject OwnerOf(Component c) => Of(c).Owner;
        public static List<Component> ComponentsOf(GameObject g) => Of(g).Components;
        public static State2 PositionOf(GameObject g) => new State2(Of(g).Position, Of(g).Rotation);
        public readonly struct State2 { public readonly Vector3 P; public readonly Quaternion R; public State2(Vector3 p, Quaternion r) { P = p; R = r; } }

        public static GameObject NewObject(string name)
        {
            var g = (GameObject)FormatterServices.GetUninitializedObject(typeof(GameObject));
            Of(g).Name = name;
            return g;
        }

        public static Transform TransformOf(GameObject g)
        {
            var s = Of(g);
            if (s.Transform is null) { s.Transform = (Transform)FormatterServices.GetUninitializedObject(typeof(Transform)); Of(s.Transform).Owner = g; }
            return s.Transform;
        }

        /// <summary>Adds a component without sending Awake, as in a prefab.</summary>
        public static Component AddToPrefab(GameObject g, Type type)
        {
            var c = (Component)Activator.CreateInstance(type, true);
            Of(c).Owner = g;
            Of(g).Components.Add(c);
            return c;
        }

        public static Component Add(GameObject g, Type type)
        {
            var c = AddToPrefab(g, type);
            Send(c, "Awake", true);
            return c;
        }

        static void Send(Component c, string message, bool always = false)
        {
            if (always || GetsMessages(c.GetType()))
                try { c.GetType().GetMethod(message, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(c, null); }
                catch (TargetInvocationException e) { Console.WriteLine($"[Error  : Unity Log] {e.InnerException}"); }
        }

        public static GameObject Clone(GameObject prefab, Vector3 position, Quaternion rotation)
        {
            var g = NewObject(NameOf(prefab) + "(Clone)");
            Of(g).Position = position;
            Of(g).Rotation = rotation;
            foreach (var original in ComponentsOf(prefab))
            {
                var copy = AddToPrefab(g, original.GetType());
                for (var t = original.GetType(); t != typeof(Component); t = t.BaseType)
                    foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)) f.SetValue(copy, f.GetValue(original));
            }
            Spawned.Add(g);
            foreach (var c in ComponentsOf(g).ToList()) Send(c, "Awake");
            return g;
        }

        public static void Destroy(Object o)
        {
            if (!Alive(o)) return;
            if (o is GameObject g) foreach (var c in ComponentsOf(g).ToList()) Send(c, "OnDestroy");
            Of(o).Dead = true;
        }

        public static object Get(GameObject g, Type type) => ComponentsOf(g).FirstOrDefault(type.IsInstanceOfType);
        public static T[] GetAll<T>(GameObject g) => ComponentsOf(g).OfType<T>().ToArray();
    }

    public static class UnityEngine_Object
    {
        public static string get_name(Object o) => World.NameOf(o);
        public static void set_name(Object o, string value) => World.SetName(o, value);
        public static bool op_Equality(Object a, Object b) => World.Alive(a) ? ReferenceEquals(a, b) : !World.Alive(b);
        public static bool op_Inequality(Object a, Object b) => !op_Equality(a, b);
        public static bool op_Implicit(Object a) => World.Alive(a);
        public static bool Equals(Object a, object b) => ReferenceEquals(a, b);
        public static int GetHashCode(Object a) => RuntimeHelpers.GetHashCode(a);
        public static string ToString(Object a) => World.NameOf(a);
        public static Object Instantiate(Object o, Vector3 p, Quaternion r) => World.Clone((GameObject)o, p, r);
        public static T Instantiate<T>(T o, Vector3 p, Quaternion r) => (T)(object)World.Clone((GameObject)(object)o, p, r);
        public static void Destroy(Object o) => World.Destroy(o);
    }

    public static class UnityEngine_GameObject
    {
        public static void ctor(GameObject g, string name) => World.SetName(g, name);
        public static Transform get_transform(GameObject g) => World.TransformOf(g);
        public static GameObject get_gameObject(GameObject g) => g;
        public static Component AddComponent(GameObject g, Type type) => World.Add(g, type);
        public static T AddComponent<T>(GameObject g) => (T)(object)World.Add(g, typeof(T));
        public static Component GetComponent(GameObject g, Type type) => (Component)World.Get(g, type);
        public static T GetComponent<T>(GameObject g) => (T)World.Get(g, typeof(T));
        public static bool TryGetComponent<T>(GameObject g, out T c) => (c = GetComponent<T>(g)) != null;
        public static T GetComponentInChildren<T>(GameObject g) => GetComponent<T>(g);
        public static T[] GetComponentsInChildren<T>(GameObject g) => World.GetAll<T>(g);
        public static T[] GetComponentsInChildren<T>(GameObject g, bool includeInactive) => World.GetAll<T>(g);
    }

    public static class UnityEngine_Component
    {
        public static GameObject get_gameObject(Component c) => World.OwnerOf(c);
        public static Transform get_transform(Component c) => World.TransformOf(World.OwnerOf(c));
        public static T GetComponent<T>(Component c) => (T)World.Get(World.OwnerOf(c), typeof(T));
        public static bool TryGetComponent<T>(Component c, out T found) => (found = GetComponent<T>(c)) != null;
        public static T GetComponentInChildren<T>(Component c) => GetComponent<T>(c);
        public static T[] GetComponentsInChildren<T>(Component c) => World.GetAll<T>(World.OwnerOf(c));
        public static T[] GetComponentsInChildren<T>(Component c, bool includeInactive) => World.GetAll<T>(World.OwnerOf(c));
    }

    public static class UnityEngine_Transform
    {
        public static Vector3 get_position(Transform t) => World.PositionOf(World.OwnerOf(t)).P;
        public static Quaternion get_rotation(Transform t) => World.PositionOf(World.OwnerOf(t)).R;
    }

    public static class UnityEngine_MonoBehaviour
    {
        // Runs to the end at once; waits take no time.
        public static Coroutine StartCoroutine(MonoBehaviour m, IEnumerator routine) { while (routine.MoveNext()) { } return null; }
    }

    public static class UnityEngine_Mathf
    {
        public static float Round(float f) => (float)Math.Round(f);
        public static float Max(float a, float b) => Math.Max(a, b);
    }

    public static class UnityEngine_Random
    {
        public static int Range(int min, int max) => World.Random.Next(min, max);
        public static float Range(float min, float max) => min + (float)World.Random.NextDouble() * (max - min);
        public static float get_value() => (float)World.Random.NextDouble();
    }

    public static class UnityEngine_Resources
    {
        public static Object Load(string path, Type type) => World.ResourceFolder.TryGetValue(path, out var g) ? g : null;
        public static T Load<T>(string path) => (T)(object)Resources.Load(path, typeof(T));
    }

    public static class UnityEngine_AssetBundle
    {
        public static AssetBundle LoadFromFile(string path)
        {
            if (!System.IO.File.Exists(path)) throw new System.IO.FileNotFoundException(path);
            return (AssetBundle)FormatterServices.GetUninitializedObject(typeof(AssetBundle));
        }
        public static T LoadAsset<T>(AssetBundle b, string name) => (T)(object)World.BundleContents(name);
    }

    public static class UnityEngine_Debug
    {
        public static void Log(object m) => Console.WriteLine($"[Info   : Unity Log] {m}");
        public static void LogWarning(object m) => Console.WriteLine($"[Warning: Unity Log] {m}");
        public static void LogError(object m) => Console.WriteLine($"[Error  : Unity Log] {m}");
        public static void LogError(object m, Object context) => LogError(m);
        public static void LogException(Exception e) => LogError(e);
    }

    public static class UnityEngine_Application
    {
        public static string get_unityVersion() => "6000.3.28f1";
        public static bool get_isBatchMode() => true; // or BepInEx writes to the engine's own log
        public static string get_productName() => "REPO";
    }
}
