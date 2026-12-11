// Builds the immersion layers of the Session scene from code, so the layout is reproducible and no
// asset download is needed: low-poly island, trees, rocks, flowers, clouds, distant islands, pollen
// motes, a procedural sunset sky and synthesized ambience/feedback sounds (high), and a grey room of
// the same footprint (low). Generated meshes, textures and sounds are saved under Assets/Tether/Art
// and Assets/Tether/Audio. Everything is seeded, so every build gives the same island.
using System;
using System.Collections.Generic;
using System.IO;
using Tether.World;
using UnityEditor;
using UnityEngine;
using Random = System.Random;

namespace Tether.EditorTools
{
    public static class SkyIslandBuilder
    {
        const string ArtDir = "Assets/Tether/Art/Generated";
        const string AudioDir = "Assets/Tether/Audio";
        const float IslandR = 9f;
        static int _tris;

        public static ImmersionManager Build(Light sun, Func<string, Color, float, Material> litMat)
        {
            // matte scenery: no specular or environment reflections (no glare at grazing angles, cheaper on Quest)
            Material mat(string name, Color c, float smooth)
            {
                var m = litMat(name, c, 0f);
                m.SetFloat("_SpecularHighlights", 0f);
                m.SetFloat("_EnvironmentReflections", 0f);
                m.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
                m.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
                EditorUtility.SetDirty(m);
                return m;
            }
            Directory.CreateDirectory(ArtDir);
            Directory.CreateDirectory(AudioDir);
            _tris = 0;
            var rng = new Random(20261207);

            var grass = mat("Grass", new Color(0.46f, 0.62f, 0.32f), 0.1f);
            var rock = mat("Rock", new Color(0.52f, 0.43f, 0.38f), 0.1f);
            var bark = mat("Bark", new Color(0.4f, 0.27f, 0.18f), 0.1f);
            var leaf = mat("Leaf", new Color(0.34f, 0.55f, 0.26f), 0.15f);
            var pine = mat("Pine", new Color(0.2f, 0.42f, 0.3f), 0.15f);
            var stone = mat("Stone", new Color(0.6f, 0.58f, 0.56f), 0.2f);
            var cloud = mat("Cloud", new Color(1f, 0.93f, 0.9f), 0f);
            var roomM = mat("Room", new Color(0.6f, 0.6f, 0.6f), 0.05f);
            var flowerMats = new[]
            {
                mat("Flower Pink", new Color(0.95f, 0.55f, 0.7f), 0.3f),
                mat("Flower White", new Color(0.97f, 0.96f, 0.92f), 0.3f),
                mat("Flower Yellow", new Color(1f, 0.85f, 0.35f), 0.3f),
            };

            var topMesh = Save(IslandTop(rng, IslandR), "IslandTop");
            var rockMesh = Save(IslandRock(rng, IslandR, 7.5f), "IslandRock");
            var blob = Save(Blob(rng, 0.12f), "Blob");
            var cone = Save(Cone(7), "Cone");
            var prism = Save(Prism(6), "Prism");

            var root = new GameObject("Environment").transform;
            var im = root.gameObject.AddComponent<ImmersionManager>();
            im.sun = sun;

            // ---- island
            var island = Layer(root, "Island");
            Put(island, "Island Top", topMesh, grass, Vector3.zero, Vector3.one, Quaternion.identity, true);
            Put(island, "Island Rock", rockMesh, rock, Vector3.zero, Vector3.one, Quaternion.identity, true);
            im.islandLayer = island.gameObject;

            // ---- vegetation: trees, rocks, flowers, all outside the play area and away from the table
            var veg = Layer(root, "Vegetation");
            var treeSpots = new List<Vector3>();
            for (int i = 0, tries = 0; i < 26 && tries < 500; tries++)
            {
                float a = (float)(rng.NextDouble() * Math.PI * 2), r = 3.2f + (float)rng.NextDouble() * 4.8f;
                var p = new Vector3(Mathf.Cos(a) * r, 0, Mathf.Sin(a) * r);
                if (treeSpots.Exists(q => (q - p).sqrMagnitude < 1.8f * 1.8f)) continue;
                if (p.z > 0 && Mathf.Abs(p.x) < 0.9f * p.z && r < 6.5f) continue; // keep the view past the table open
                treeSpots.Add(p);
                float h = 0.85f + (float)rng.NextDouble() * 0.5f;
                var t = new GameObject("Tree").transform;
                t.SetParent(veg, false);
                t.position = p;
                t.rotation = Quaternion.Euler(0, (float)rng.NextDouble() * 360, 0);
                if (i % 3 == 0)
                {
                    Put(t, "Trunk", prism, bark, p + Vector3.up * 0.5f * h, new Vector3(0.22f, 1f * h, 0.22f), t.rotation, true);
                    for (int k = 0; k < 3; k++)
                        Put(t, "Needles", cone, pine, p + Vector3.up * h * (0.75f + 0.55f * k),
                            Vector3.one * h * (1.5f - 0.38f * k) * new Vector3(1, 0.9f, 1).y, t.rotation, true);
                }
                else
                {
                    Put(t, "Trunk", prism, bark, p + Vector3.up * 0.75f * h, new Vector3(0.2f, 1.5f * h, 0.2f), t.rotation, true);
                    Put(t, "Crown", blob, leaf, p + Vector3.up * 1.9f * h, new Vector3(1.7f, 1.4f, 1.7f) * h, t.rotation, true);
                    Put(t, "Crown", blob, leaf, p + new Vector3(0.35f, 1.55f, 0.2f) * h, Vector3.one * 1.0f * h, t.rotation, true);
                }
                i++;
            }
            for (int i = 0; i < 16; i++)
            {
                var p = Ring(rng, 2.4f, 8.3f);
                float s = 0.25f + (float)rng.NextDouble() * 0.6f;
                Put(veg, "Rock", blob, stone, p + Vector3.up * s * 0.15f, new Vector3(s, s * 0.6f, s * 0.85f),
                    Quaternion.Euler(0, (float)rng.NextDouble() * 360, 0), true);
            }
            for (int i = 0; i < 60; i++)
            {
                var p = Ring(rng, 1.5f, 8f);
                Put(veg, "Flower", blob, flowerMats[i % 3], p + Vector3.up * 0.05f, Vector3.one * 0.07f, Quaternion.identity, true);
            }
            im.vegetationLayer = veg.gameObject;

            // ---- sky: distant islands drifting slowly
            var sky = Layer(root, "Sky");
            for (int i = 0; i < 6; i++)
            {
                float a = i * 60f + (float)rng.NextDouble() * 30f, r = 45f + (float)rng.NextDouble() * 60f;
                var p = Quaternion.Euler(0, a, 0) * new Vector3(0, 0, r) + Vector3.up * (-10f + (float)rng.NextDouble() * 18f);
                float s = 0.25f + (float)rng.NextDouble() * 0.45f;
                var isl = new GameObject("Distant Island").transform;
                isl.SetParent(sky, false);
                isl.position = p;
                Put(isl, "Top", topMesh, grass, p, Vector3.one * s, Quaternion.identity, false);
                Put(isl, "Rock", rockMesh, rock, p, Vector3.one * s, Quaternion.identity, false);
                for (int k = 0; k < 3; k++)
                    Put(isl, "Tree", blob, leaf, p + new Vector3(((float)rng.NextDouble() - 0.5f) * 8f * s, 1.6f * s, ((float)rng.NextDouble() - 0.5f) * 8f * s),
                        Vector3.one * 2.2f * s, Quaternion.identity, false);
                isl.gameObject.AddComponent<Drift>().degreesPerSecond = 0.15f;
            }
            var skyMat = SkyboxMaterial();
            im.skyboxHigh = skyMat;
            im.skyLayer = sky.gameObject;

            // ---- clouds: puffy clusters around and below the island
            var clouds = Layer(root, "Clouds");
            for (int i = 0; i < 22; i++)
            {
                float a = (float)(rng.NextDouble() * 360), r = 22f + (float)rng.NextDouble() * 55f;
                var p = Quaternion.Euler(0, a, 0) * new Vector3(0, 0, r) + Vector3.up * (-18f + (float)rng.NextDouble() * 26f);
                var c = new GameObject("Cloud").transform;
                c.SetParent(clouds, false);
                c.position = p;
                float s = 2.5f + (float)rng.NextDouble() * 3.5f;
                int puffs = 4 + rng.Next(3);
                for (int k = 0; k < puffs; k++)
                    Put(c, "Puff", blob, cloud, p + new Vector3((k - puffs / 2f) * s * 0.55f, (float)rng.NextDouble() * s * 0.3f, ((float)rng.NextDouble() - 0.5f) * s * 0.6f),
                        new Vector3(1.3f, 0.8f, 1f) * s * (0.6f + (float)rng.NextDouble() * 0.5f), Quaternion.identity, false);
                var d = c.gameObject.AddComponent<Drift>();
                d.degreesPerSecond = 0.4f + (float)rng.NextDouble() * 0.5f;
            }
            im.cloudLayer = clouds.gameObject;

            // ---- particles: warm pollen motes floating around the participant
            var parts = Layer(root, "Particles");
            Motes(parts);
            im.particleLayer = parts.gameObject;

            // ---- ambience: wind from four sides, birds in some trees
            var amb = Layer(root, "Ambience");
            var wind = Wav("wind", Wind(rng));
            var chirp = Wav("bird", Chirp());
            foreach (var p in new[] { new Vector3(7, 2, 7), new Vector3(-7, 2, 7), new Vector3(7, 2, -7), new Vector3(-7, 2, -7) })
            {
                var src = Source(amb, "Wind", p, wind, 0.3f, true);
                src.minDistance = 5f;
                src.maxDistance = 40f;
            }
            for (int i = 0; i < Mathf.Min(5, treeSpots.Count); i++)
            {
                var src = Source(amb, "Bird", treeSpots[i * 4 % treeSpots.Count] + Vector3.up * 2.2f, chirp, 0.35f, false);
                src.gameObject.AddComponent<Chirper>();
            }
            im.ambienceLayer = amb.gameObject;
            im.pickupClip = Wav("pickup", Pop());
            im.placeClip = Wav("place", Chime());

            // ---- low immersion: plain grey room, same footprint as the island's walkable middle
            var room = Layer(root, "Room");
            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            Finish(room, floor, "Room Floor", roomM, Vector3.zero, new Vector3(0.8f, 1, 0.8f));
            const float W = 8f, H = 3f;
            foreach (var (p, s) in new[]
            {
                (new Vector3(0, H / 2, W / 2), new Vector3(W, H, 0.1f)), (new Vector3(0, H / 2, -W / 2), new Vector3(W, H, 0.1f)),
                (new Vector3(W / 2, H / 2, 0), new Vector3(0.1f, H, W)), (new Vector3(-W / 2, H / 2, 0), new Vector3(0.1f, H, W)),
                (new Vector3(0, H, 0), new Vector3(W, 0.1f, W)),
            })
                Finish(room, GameObject.CreatePrimitive(PrimitiveType.Cube), "Room Shell", roomM, p, s);
            im.roomLayer = room.gameObject;

            Debug.Log($"[Tether] sky island built: ~{_tris} triangles in the immersion layers");
            return im;
        }

        // ------------------------------------------------------------------ scene helpers
        static Transform Layer(Transform root, string name)
        {
            var t = new GameObject(name).transform;
            t.SetParent(root, false);
            return t;
        }

        static void Put(Transform parent, string name, Mesh mesh, Material m, Vector3 pos, Vector3 scale, Quaternion rot, bool isStatic)
        {
            var g = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
            g.transform.SetParent(parent, true);
            g.transform.SetPositionAndRotation(pos, rot);
            g.transform.localScale = scale;
            g.GetComponent<MeshFilter>().sharedMesh = mesh;
            var r = g.GetComponent<MeshRenderer>();
            r.sharedMaterial = m;
            r.shadowCastingMode = name is "Flower" or "Puff" or "Top" or "Rock" ? UnityEngine.Rendering.ShadowCastingMode.Off : UnityEngine.Rendering.ShadowCastingMode.On;
            if (isStatic) GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.BatchingStatic);
            _tris += mesh.triangles.Length / 3;
        }

        static void Finish(Transform parent, GameObject g, string name, Material m, Vector3 pos, Vector3 scale)
        {
            g.name = name;
            g.transform.SetParent(parent, false);
            g.transform.position = pos;
            g.transform.localScale = scale;
            g.GetComponent<Renderer>().sharedMaterial = m;
            UnityEngine.Object.DestroyImmediate(g.GetComponent<Collider>()); // the shared Floor collider does physics
            GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.BatchingStatic);
        }

        static Vector3 Ring(Random rng, float rMin, float rMax)
        {
            while (true)
            {
                float a = (float)(rng.NextDouble() * Math.PI * 2), r = rMin + (float)rng.NextDouble() * (rMax - rMin);
                var p = new Vector3(Mathf.Cos(a) * r, 0, Mathf.Sin(a) * r);
                bool playArea = Mathf.Abs(p.x) < 1.3f && Mathf.Abs(p.z) < 1.3f;
                if (!playArea) return p;
            }
        }

        static AudioSource Source(Transform parent, string name, Vector3 pos, AudioClip clip, float vol, bool loop)
        {
            var g = new GameObject(name);
            g.transform.SetParent(parent, false);
            g.transform.position = pos;
            var s = g.AddComponent<AudioSource>();
            s.clip = clip;
            s.volume = vol;
            s.loop = loop;
            s.playOnAwake = loop;
            s.spatialBlend = 1f;
            s.rolloffMode = AudioRolloffMode.Linear;
            s.minDistance = 2f;
            s.maxDistance = 25f;
            return s;
        }

        static void Motes(Transform parent)
        {
            var g = new GameObject("Pollen");
            g.transform.SetParent(parent, false);
            g.transform.position = new Vector3(0, 1.4f, 0);
            var ps = g.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.duration = 10f;
            main.loop = true;
            main.prewarm = true;
            main.startLifetime = 9f;
            main.startSpeed = 0.04f;
            main.startSize = new ParticleSystem.MinMaxCurve(0.012f, 0.03f);
            main.startColor = new Color(1f, 0.88f, 0.6f, 0.85f);
            main.maxParticles = 120;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            var em = ps.emission;
            em.rateOverTime = 10f;
            var sh = ps.shape;
            sh.shapeType = ParticleSystemShapeType.Sphere;
            sh.radius = 5f;
            var noise = ps.noise;
            noise.enabled = true;
            noise.strength = 0.08f;
            noise.frequency = 0.3f;
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
                new[] { new GradientAlphaKey(0, 0), new GradientAlphaKey(1, 0.2f), new GradientAlphaKey(1, 0.8f), new GradientAlphaKey(0, 1) });
            col.color = grad;
            var r = g.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = MoteMaterial();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        // ------------------------------------------------------------------ materials
        static Material SkyboxMaterial()
        {
            string p = $"{ArtDir}/SunsetSky.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(p);
            if (m == null) { m = new Material(Shader.Find("Skybox/Procedural")); AssetDatabase.CreateAsset(m, p); }
            m.SetFloat("_SunDisk", 2f);            // high quality sun disc
            m.SetFloat("_SunSize", 0.035f);
            m.SetFloat("_SunSizeConvergence", 3f);
            m.SetFloat("_AtmosphereThickness", 1.35f);
            m.SetColor("_SkyTint", new Color(0.42f, 0.46f, 0.64f));
            m.SetColor("_GroundColor", new Color(0.95f, 0.78f, 0.74f)); // hazy cloud sea below the horizon
            m.SetFloat("_Exposure", 1.25f);
            EditorUtility.SetDirty(m);
            return m;
        }

        static Material MoteMaterial()
        {
            string tp = $"{ArtDir}/SoftDot.png";
            if (!File.Exists(tp))
            {
                const int n = 32;
                var tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
                for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(n / 2f, n / 2f)) / (n / 2f);
                    float a = Mathf.Clamp01(1 - d);
                    tex.SetPixel(x, y, new Color(1, 1, 1, a * a));
                }
                File.WriteAllBytes(tp, tex.EncodeToPNG());
                UnityEngine.Object.DestroyImmediate(tex);
                AssetDatabase.ImportAsset(tp);
            }
            var dot = AssetDatabase.LoadAssetAtPath<Texture2D>(tp);
            string p = $"{ArtDir}/Mote.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(p);
            if (m == null) { m = new Material(Shader.Find("Universal Render Pipeline/Particles/Unlit")); AssetDatabase.CreateAsset(m, p); }
            m.SetTexture("_BaseMap", dot);
            m.SetFloat("_Surface", 1);   // transparent
            m.SetFloat("_Blend", 2);     // additive
            m.SetOverrideTag("RenderType", "Transparent");
            m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);
            m.SetInt("_ZWrite", 0);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.EnableKeyword("_BLENDMODE_ADD");
            m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            EditorUtility.SetDirty(m);
            return m;
        }

        // ------------------------------------------------------------------ meshes (flat-shaded low poly)
        static Mesh Save(Mesh m, string name)
        {
            string p = $"{ArtDir}/{name}.asset";
            var old = AssetDatabase.LoadAssetAtPath<Mesh>(p);
            if (old != null) { old.Clear(); EditorUtility.CopySerialized(m, old); return old; }
            AssetDatabase.CreateAsset(m, p);
            return m;
        }

        static Mesh Flat(string name, List<Vector3> v, List<int> t)
        {
            var vs = new Vector3[t.Count];
            var ts = new int[t.Count];
            for (int i = 0; i < t.Count; i++) { vs[i] = v[t[i]]; ts[i] = i; }
            var m = new Mesh { name = name, vertices = vs, triangles = ts };
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        static float Edge(Random rng, float r, int i, int n) =>
            r * (1f + 0.08f * Mathf.Sin(i * 6.283f * 3 / n) + 0.05f * Mathf.Sin(i * 6.283f * 7 / n + 1.3f) + 0.03f * (float)(rng.NextDouble() - 0.5));

        static readonly Dictionary<int, float> _edgeCache = new();

        /// <summary>Gently domed grass disc with an irregular edge, top at y = 0 over the middle.</summary>
        static Mesh IslandTop(Random rng, float radius)
        {
            const int n = 36;
            float[] rings = { 0f, 0.35f, 0.65f, 0.88f, 1f };
            float[] drop = { 0f, 0f, -0.02f, -0.08f, -0.22f };
            _edgeCache.Clear();
            for (int i = 0; i < n; i++) _edgeCache[i] = Edge(rng, radius, i, n);
            var v = new List<Vector3> { Vector3.zero };
            for (int k = 1; k < rings.Length; k++)
            for (int i = 0; i < n; i++)
            {
                float a = i * Mathf.PI * 2 / n, r = _edgeCache[i] * rings[k];
                v.Add(new Vector3(Mathf.Cos(a) * r, drop[k] - (k == 1 ? 0 : (float)rng.NextDouble() * 0.02f), Mathf.Sin(a) * r));
            }
            var t = new List<int>();
            for (int i = 0; i < n; i++) t.AddRange(new[] { 0, 1 + (i + 1) % n, 1 + i });
            for (int k = 1; k < rings.Length - 1; k++)
            for (int i = 0; i < n; i++)
            {
                int a = 1 + (k - 1) * n + i, b = 1 + (k - 1) * n + (i + 1) % n, c = 1 + k * n + i, d = 1 + k * n + (i + 1) % n;
                t.AddRange(new[] { a, b, c, b, d, c });
            }
            // the middle 3 m is flat at y = 0 so the visible ground matches the physics floor
            for (int i = 0; i < v.Count; i++) if (new Vector2(v[i].x, v[i].z).magnitude < 3f) v[i] = new Vector3(v[i].x, 0, v[i].z);
            return Flat("IslandTop", v, t);
        }

        /// <summary>Jagged rock cone hanging under the island.</summary>
        static Mesh IslandRock(Random rng, float radius, float depth)
        {
            const int n = 36;
            float[] fr = { 1f, 0.85f, 0.62f, 0.4f, 0.18f };
            float[] fy = { -0.22f, -1.2f, -3f, -5f, -6.6f };
            var v = new List<Vector3>();
            for (int k = 0; k < fr.Length; k++)
            for (int i = 0; i < n; i++)
            {
                float a = i * Mathf.PI * 2 / n;
                float r = _edgeCache[i] * fr[k] * (k == 0 ? 1f : 0.85f + 0.3f * (float)rng.NextDouble());
                v.Add(new Vector3(Mathf.Cos(a) * r, fy[k] * depth / 6.6f + (k == 0 ? 0 : ((float)rng.NextDouble() - 0.5f) * 0.6f), Mathf.Sin(a) * r));
            }
            v.Add(new Vector3(0.3f, -depth, -0.2f));
            int tip = v.Count - 1;
            var t = new List<int>();
            for (int k = 0; k < fr.Length - 1; k++)
            for (int i = 0; i < n; i++)
            {
                int a = k * n + i, b = k * n + (i + 1) % n, c = (k + 1) * n + i, d = (k + 1) * n + (i + 1) % n;
                t.AddRange(new[] { a, c, b, b, c, d });
            }
            int last = (fr.Length - 1) * n;
            for (int i = 0; i < n; i++) t.AddRange(new[] { last + i, tip, last + (i + 1) % n });
            return Flat("IslandRock", v, t);
        }

        /// <summary>Lumpy low-poly sphere of radius 0.5 (icosahedron subdivided once, jittered): 80 triangles.</summary>
        static Mesh Blob(Random rng, float jitter)
        {
            float g = (1 + Mathf.Sqrt(5)) / 2;
            var v = new List<Vector3>
            {
                new(-1, g, 0), new(1, g, 0), new(-1, -g, 0), new(1, -g, 0), new(0, -1, g), new(0, 1, g),
                new(0, -1, -g), new(0, 1, -g), new(g, 0, -1), new(g, 0, 1), new(-g, 0, -1), new(-g, 0, 1),
            };
            int[] f =
            {
                0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
                3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1,
            };
            var mid = new Dictionary<long, int>();
            int Mid(int a, int b)
            {
                long key = Math.Min(a, b) * 1000L + Math.Max(a, b);
                if (mid.TryGetValue(key, out var i)) return i;
                v.Add((v[a] + v[b]) / 2);
                return mid[key] = v.Count - 1;
            }
            var t = new List<int>();
            for (int i = 0; i < f.Length; i += 3)
            {
                int a = f[i], b = f[i + 1], c = f[i + 2], ab = Mid(a, b), bc = Mid(b, c), ca = Mid(c, a);
                t.AddRange(new[] { a, ab, ca, b, bc, ab, c, ca, bc, ab, bc, ca });
            }
            for (int i = 0; i < v.Count; i++) v[i] = v[i].normalized * 0.5f * (1 + jitter * ((float)rng.NextDouble() - 0.5f) * 2);
            return Flat("Blob", v, t);
        }

        /// <summary>Cone of height 1 and base diameter 1, base centred at y = -0.5.</summary>
        static Mesh Cone(int sides)
        {
            var v = new List<Vector3> { new(0, 0.5f, 0), new(0, -0.5f, 0) };
            for (int i = 0; i < sides; i++) { float a = i * Mathf.PI * 2 / sides; v.Add(new Vector3(Mathf.Cos(a) * 0.5f, -0.5f, Mathf.Sin(a) * 0.5f)); }
            var t = new List<int>();
            for (int i = 0; i < sides; i++)
            {
                int a = 2 + i, b = 2 + (i + 1) % sides;
                t.AddRange(new[] { 0, b, a, 1, a, b });
            }
            return Flat("Cone", v, t);
        }

        /// <summary>Upright prism of height 1 and diameter 1, centred.</summary>
        static Mesh Prism(int sides)
        {
            var v = new List<Vector3>();
            for (int i = 0; i < sides; i++)
            {
                float a = i * Mathf.PI * 2 / sides;
                v.Add(new Vector3(Mathf.Cos(a) * 0.5f, -0.5f, Mathf.Sin(a) * 0.5f));
                v.Add(new Vector3(Mathf.Cos(a) * 0.42f, 0.5f, Mathf.Sin(a) * 0.42f));
            }
            var t = new List<int>();
            for (int i = 0; i < sides; i++)
            {
                int a = 2 * i, b = 2 * i + 1, c = 2 * ((i + 1) % sides), d = c + 1;
                t.AddRange(new[] { a, b, c, c, b, d });
            }
            return Flat("Prism", v, t);
        }

        // ------------------------------------------------------------------ synthesized sounds
        const int Rate = 22050;

        static AudioClip Wav(string name, float[] samples)
        {
            string p = $"{AudioDir}/{name}.wav";
            using (var fs = File.Create(p))
            using (var w = new BinaryWriter(fs))
            {
                w.Write("RIFF".ToCharArray()); w.Write(36 + samples.Length * 2); w.Write("WAVE".ToCharArray());
                w.Write("fmt ".ToCharArray()); w.Write(16); w.Write((short)1); w.Write((short)1);
                w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
                w.Write("data".ToCharArray()); w.Write(samples.Length * 2);
                foreach (var s in samples) w.Write((short)Mathf.Clamp(s * 32767f, -32767, 32767));
            }
            AssetDatabase.ImportAsset(p);
            return AssetDatabase.LoadAssetAtPath<AudioClip>(p);
        }

        /// <summary>12 s seamless loop of soft gusting wind (smoothed noise with a slow swell).</summary>
        static float[] Wind(Random rng)
        {
            int n = Rate * 12, fade = Rate;
            var raw = new float[n + fade];
            float lp = 0, lp2 = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                float white = (float)rng.NextDouble() * 2 - 1;
                lp += (white - lp) * 0.02f;
                lp2 += (lp - lp2) * 0.05f;
                raw[i] = lp2;
            }
            var o = new float[n];
            float peak = 1e-6f;
            for (int i = 0; i < n; i++)
            {
                float s = raw[i];
                if (i < fade) { float k = i / (float)fade; s = s * k + raw[n + i] * (1 - k); } // crossfade the tail into the head
                float swell = 0.65f + 0.35f * Mathf.Sin(i * 2 * Mathf.PI / n * 2) * Mathf.Sin(i * 2 * Mathf.PI / n * 3 + 0.7f);
                o[i] = s * swell;
                peak = Mathf.Max(peak, Mathf.Abs(o[i]));
            }
            for (int i = 0; i < n; i++) o[i] = o[i] / peak * 0.7f;
            return o;
        }

        /// <summary>Three quick rising whistles.</summary>
        static float[] Chirp()
        {
            var o = new float[(int)(Rate * 0.55f)];
            double ph = 0;
            for (int c = 0; c < 3; c++)
            {
                int start = (int)(Rate * 0.17f * c), len = (int)(Rate * 0.09f);
                for (int i = 0; i < len && start + i < o.Length; i++)
                {
                    float k = i / (float)len;
                    float f = 2600 + 1600 * k + 300 * Mathf.Sin(k * 30);
                    ph += 2 * Math.PI * f / Rate;
                    o[start + i] = (float)Math.Sin(ph) * Mathf.Sin(k * Mathf.PI) * 0.5f;
                }
            }
            return o;
        }

        static float[] Pop()
        {
            var o = new float[(int)(Rate * 0.09f)];
            double ph = 0;
            for (int i = 0; i < o.Length; i++)
            {
                float k = i / (float)o.Length;
                ph += 2 * Math.PI * (520 + 500 * k) / Rate;
                o[i] = (float)Math.Sin(ph) * (1 - k) * (1 - k) * Mathf.Min(1, i / 60f) * 0.6f;
            }
            return o;
        }

        static float[] Chime()
        {
            var o = new float[(int)(Rate * 0.7f)];
            for (int i = 0; i < o.Length; i++)
            {
                float t = i / (float)Rate, env = Mathf.Exp(-t * 6f) * Mathf.Min(1, i / 80f);
                o[i] = (Mathf.Sin(2 * Mathf.PI * 880 * t) * 0.5f + Mathf.Sin(2 * Mathf.PI * 1320 * t) * 0.3f + Mathf.Sin(2 * Mathf.PI * 1760 * t) * 0.12f) * env * 0.5f;
            }
            return o;
        }
    }
}
