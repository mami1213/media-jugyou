using System.Collections.Generic;
using UnityEngine;

namespace TailArmWorkshop
{
    public static class SalvageArena
    {
        public static void Build(Transform parent)
        {
            var deck = new DeckMesh();
            deck.Slab(Vector2.zero, 6.98f, 6.98f, .88f, -.50f, -.23f, Finish.Frame, Finish.Frame);
            deck.Slab(Vector2.zero, 6.90f, 6.90f, .83f, -.23f, -.14f, Finish.Edge, Finish.Edge);
            deck.Slab(Vector2.zero, 6.83f, 6.83f, .78f, -.14f, -.055f, Finish.Frame, Finish.Frame);
            deck.Slab(Vector2.zero, 6.07f, 6.07f, .13f, -.055f, -.040f, Finish.Joint, Finish.Joint);

            // Flush ceramic-faced panels leave a real recessed expansion joint between tiles.
            for (int row = 0; row < 6; row++)
            for (int column = 0; column < 6; column++)
            {
                var center = new Vector2(-5f + column * 2f, -5f + row * 2f);
                Finish surface = (row == 0 || row == 5) ? Finish.Border :
                    (column + 2 * row) % 5 == 0 ? Finish.PanelAlt : Finish.Panel;
                deck.Slab(center, .988f, .988f, .052f, -.040f, -.019f, surface, Finish.Joint);
                if (row == 0 || row == 5 || column == 0 || column == 5)
                {
                    deck.Bolt(center + new Vector2(-.85f, -.85f));
                    deck.Bolt(center + new Vector2(.85f, .85f));
                }
            }

            for (int side = -1; side <= 1; side += 2)
            {
                // Flush service ducts frame the sorting surface. Their lamps stay below floor level.
                for (int i = -2; i <= 2; i++)
                {
                    float z = i * 2.25f;
                    var duct = new Vector2(side * 6.43f, z);
                    deck.Slab(duct, .26f, .97f, .075f, -.055f, -.033f, Finish.Edge, Finish.Frame);
                    deck.Slab(duct, .195f, .84f, .045f, -.033f, -.030f, Finish.Joint, Finish.Joint);
                    for (int fin = -4; fin <= 4; fin++)
                    {
                        Vector2 a = duct + new Vector2(-.15f, fin * .155f - .035f);
                        Vector2 b = duct + new Vector2(.15f, fin * .155f + .035f);
                        deck.Stripe(a, b, .055f, -.025f, Finish.Edge);
                    }
                    deck.Stripe(duct + new Vector2(side * .28f, -.65f),
                                duct + new Vector2(side * .28f, -.25f), .047f, -.044f, Finish.Lamp);
                }

                for (int bay = -1; bay <= 1; bay++)
                {
                    var center = new Vector2(bay * 3.55f, side * 6.43f);
                    deck.Slab(center, 1.54f, .25f, .09f, -.055f, -.034f, Finish.Edge, Finish.Frame);
                    deck.Stripe(center + Vector2.left * 1.35f, center + Vector2.right * 1.35f,
                                .115f, -.030f, Finish.Frame);
                    for (int stripe = -2; stripe <= 2; stripe++)
                    {
                        Vector2 p = center + new Vector2(stripe * .16f, 0);
                        deck.Stripe(p + new Vector2(-.04f, -.05f), p + new Vector2(.04f, .05f),
                                    .052f, -.025f, Finish.Caution);
                    }
                }
            }

            // Index rings belong to the crane pivot. The sector facing the sorting pads is open.
            for (int quadrant = 0; quadrant < 4; quadrant++)
            {
                float start = quadrant * 90f;
                deck.Arc(1.12f, .085f, start + 6f, start + 84f, Finish.Mark);
                deck.Arc(1.25f, .023f, start + 4f, start + 86f, Finish.Mark);
            }
            for (int i = 0; i < 36; i++)
            {
                Vector2 ray = Direction(i * 10f);
                deck.Stripe(ray * 1.31f, ray * (i % 3 == 0 ? 1.48f : 1.38f),
                            i % 3 == 0 ? .034f : .019f, -.009f, Finish.Mark);
            }
            deck.Arc(3.49f, .036f, -79f, 79f, Finish.SeamPaint);
            for (int i = 0; i < 18; i++)
                deck.Arc(3.62f, .021f, -79f + i * 9f, -74f + i * 9f, Finish.SeamPaint);

            // The camera looks towards +Z; the three bays sit behind the operator.
            var bays = new[] { new Vector2(-4.6f, -1.9f), new Vector2(0, -4.9f), new Vector2(4.6f, -1.9f) };
            var inks = new[] { Finish.LightBlue, Finish.Yellow, Finish.Rose };
            for (int bay = 0; bay < bays.Length; bay++)
            {
                Vector2 forwards = bays[bay].normalized;
                Vector2 cross = new Vector2(forwards.y, -forwards.x);
                for (int i = 0; i < 2; i++)
                {
                    Vector2 tip = forwards * (2.39f + .26f * i);
                    deck.Stripe(tip - forwards * .13f + cross * .13f, tip, .045f, -.010f, inks[bay]);
                    deck.Stripe(tip, tip - forwards * .13f - cross * .13f, .045f, -.010f, inks[bay]);
                }
            }
            deck.Install(parent);
        }

        private enum Finish { Frame, Edge, Joint, Panel, PanelAlt, Border, Mark, SeamPaint, Lamp, Caution, LightBlue, Yellow, Rose }

        private static Vector2 Direction(float degrees)
        {
            float r = degrees * Mathf.Deg2Rad;
            return new Vector2(Mathf.Sin(r), Mathf.Cos(r));
        }

        private sealed class DeckMesh
        {
            private readonly List<Vector3> vertices = new List<Vector3>();
            private readonly List<int>[] triangles = new List<int>[(int)Finish.Rose + 1];

            public DeckMesh()
            {
                for (int i = 0; i < triangles.Length; i++) triangles[i] = new List<int>();
            }

            private static Vector3 At(Vector2 p, float y) => new Vector3(p.x, y, p.y);

            private void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Finish mat)
            {
                int n = vertices.Count;
                vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
                List<int> t = triangles[(int)mat];
                t.Add(n); t.Add(n + 1); t.Add(n + 2); t.Add(n); t.Add(n + 2); t.Add(n + 3);
            }

            public void Slab(Vector2 c, float x, float z, float cut, float bottom, float top, Finish surface, Finish wall)
            {
                var corners = new[] {
                    new Vector2(-x + cut, -z), new Vector2(-x, -z + cut), new Vector2(-x, z - cut),
                    new Vector2(-x + cut, z), new Vector2(x - cut, z), new Vector2(x, z - cut),
                    new Vector2(x, -z + cut), new Vector2(x - cut, -z)
                };
                int n = vertices.Count;
                foreach (Vector2 p in corners) vertices.Add(At(c + p, top));
                for (int i = 1; i < corners.Length - 1; i++)
                {
                    var t = triangles[(int)surface];
                    t.Add(n); t.Add(n + i); t.Add(n + i + 1);
                }
                for (int i = 0; i < corners.Length; i++)
                {
                    Vector2 a = c + corners[i], b = c + corners[(i + 1) % corners.Length];
                    Quad(At(a, top), At(a, bottom), At(b, bottom), At(b, top), wall);
                }
            }

            public void Stripe(Vector2 a, Vector2 b, float width, float y, Finish surface)
            {
                Vector2 d = (b - a).normalized;
                Vector2 r = new Vector2(-d.y, d.x) * (.5f * width);
                Quad(At(a + r, y), At(b + r, y), At(b - r, y), At(a - r, y), surface);
            }

            public void Arc(float radius, float width, float from, float to, Finish mat)
            {
                int segments = Mathf.CeilToInt((to - from) / 4f);
                float inner = radius - width * .5f, outer = radius + width * .5f;
                Vector2 a = Direction(from);
                for (int i = 1; i <= segments; i++)
                {
                    Vector2 b = Direction(Mathf.Lerp(from, to, (float)i / segments));
                    Quad(At(a * outer, -.011f), At(b * outer, -.011f),
                         At(b * inner, -.011f), At(a * inner, -.011f), mat);
                    a = b;
                }
            }

            public void Bolt(Vector2 p)
            {
                Stripe(p + new Vector2(-.033f, -.033f), p + new Vector2(.033f, .033f), .027f, -.010f, Finish.SeamPaint);
            }

            public void Install(Transform parent)
            {
                var mesh = new Mesh { name = "Orbital sorting deck", subMeshCount = triangles.Length };
                mesh.SetVertices(vertices);
                for (int i = 0; i < triangles.Length; i++) mesh.SetTriangles(triangles[i], i);
                mesh.RecalculateNormals(); mesh.RecalculateBounds();
                var obj = new GameObject(mesh.name);
                obj.transform.SetParent(parent, false);
                obj.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = obj.AddComponent<MeshRenderer>();
                var materials = new Material[triangles.Length];
                var colors = new[] { "#233039", "#536568", "#354345", "#A2ACA1", "#9CA69D",
                                     "#929F96", "#446363", "#768980", "#7BDEDE", "#D8AA5A",
                                     "#346F9F", "#8A710D", "#AE5276" };
                var shader = Shader.Find("Standard");
                for (int i = 0; i < materials.Length; i++)
                {
                    ColorUtility.TryParseHtmlString(colors[i], out Color color);
                    var mat = new Material(shader) { name = "Deck " + (Finish)i, color = color };
                    mat.SetFloat("_Metallic", i <= (int)Finish.Joint ? .40f : .04f);
                    mat.SetFloat("_Glossiness", i <= (int)Finish.Joint ? .40f : .15f);
                    if (i == (int)Finish.Lamp)
                    {
                        mat.EnableKeyword("_EMISSION");
                        mat.SetColor("_EmissionColor", color * .68f);
                    }
                    materials[i] = mat;
                }
                renderer.sharedMaterials = materials;
            }
        }
    }
}
