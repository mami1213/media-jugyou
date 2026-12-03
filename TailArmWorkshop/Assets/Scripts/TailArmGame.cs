using System;
using UnityEngine;

namespace TailArmWorkshop
{
    [DisallowMultipleComponent]
    public sealed partial class TailArmGame : MonoBehaviour
    {
        private const int Waves = 3;
        private const float MaxYaw = 90f;
        private const float WaistYawForFullTail = 60f;
        private const float TailYawCurveExponent = 2f;
        private const float MinReach = 1.8f;
        private const float MaxReach = 5.75f;
        private const float BackbendReachSensitivity = .6f;
        private const float GripRadius = .90f;
        private const float DockRadius = 1.25f;
        private const double DwellSeconds = 1.0;
        private const double DwellFrameGapSeconds = .25;
        private const float StartCenterDegrees = 12f;
        private const float StartSwingDegrees = 25f;
        private const int StartSwingCount = 3;
        private const float TimeLimit = 100f;

        private static readonly Vector3[] DockPositions =
        {
            new Vector3(-4.6f, 0f, -1.9f), new Vector3(0f, 0f, -4.9f), new Vector3(4.6f, 0f, -1.9f)
        };
        private static readonly string[] DockNames = { "水色", "黄色", "ピンク" };
        private static readonly Color[] DockColors =
        {
            new Color32(105, 199, 255, 255), new Color32(255, 225, 59, 255), new Color32(250, 99, 151, 255)
        };
        private const float CellReach = 4.65f;
        private const float YellowCellReach = 3.72f;
        // 水色とピンクは反対側へ、黄色は端から中央へ運ぶ。
        private static readonly float[,] TokenAngles =
        {
            { 42f, -75f, -51f },
            { 51f,  75f, -44f },
            { 49f, -75f, -52f }
        };

        private sealed class Cell
        {
            public int ColorIndex;
            public Transform Model;
            public Vector3 Home;
            public bool Sorted;
        }

        private readonly TailArmImuLink imu = new TailArmImuLink();
        private readonly System.Collections.Generic.List<UnityEngine.Object> resources =
            new System.Collections.Generic.List<UnityEngine.Object>();
        private readonly Cell[] cells = new Cell[3];
        private readonly Transform[] shafts = new Transform[4];
        private readonly Transform[] shells = new Transform[4];
        private readonly Transform[] joints = new Transform[4];
        private readonly Transform[] claws = new Transform[2];
        private readonly Vector3[] armNodes = new Vector3[5];
        private readonly Material[] colored = new Material[3];

        private Camera viewCamera;
        private Transform level;
        private Transform tipModel;
        private Transform targetRing;
        private Renderer ringRenderer;
        private Material ringIdle;
        private Material ringReady;
        private Material ringBlocked;
        private Material metal;
        private Material dark;
        private Material white;
        private Material accent;
        private Material armLight;
        private AudioSource speaker;
        private AudioClip startSound;
        private AudioClip grabSound;
        private AudioClip sortSound;
        private AudioClip missSound;
        private Cell carried;

        private float yaw;
        private float reach = 3.2f;
        private float yawTarget;
        private float reachTarget = 3.2f;
        private float timeElapsed;
        private int wave;
        private int sorted;
        private bool timerStarted;
        private int startSwings;
        private int lastSwingSide;
        private bool startCenterSeen;
        private bool finished;
        private bool timedOut;
        private bool mouseMode;
        private bool enteredBodyMode;
        private bool armClose;
        private Cell dwellTarget;
        private double dwellStartedAt;
        private double dwellUpdatedAt;
        private float dwellProgress;
        private string notice = "";
        private float noticeUntil;
        private float best;
        private int playerViewWidth;
        private int playerViewHeight;
        private string port = "COM3";

        private Vector3 TipPosition => armNodes[4];

        private void Awake()
        {
            Application.targetFrameRate = 60;
            Application.runInBackground = false;
            best = PlayerPrefs.GetFloat("TailArmWorkshop.BestSeconds", 0f);
            BuildScene();
            ResetGame();
        }

        private void BuildScene()
        {
            level = Child("Workshop", transform);
            SalvageArena.Build(level);
            BuildCameraAndLight();

            dark = MakeMaterial("Graphite", new Color32(23, 33, 44, 255), .42f, .34f);
            metal = MakeMaterial("Brushed alloy", new Color32(99, 123, 136, 255), .54f, .49f);
            white = MakeMaterial("Pearl ceramic", new Color32(217, 235, 235, 255), .26f, .4f);
            accent = MakeMaterial("Robot teal", new Color32(26, 145, 157, 255), .4f, .52f);
            armLight = MakeMaterial("Arm signal", DockColors[0], .15f, .46f, .24f);
            ringIdle = MakeMaterial("Cursor idle", new Color32(54, 123, 146, 255), .2f, .25f, .24f);
            ringReady = MakeMaterial("Cursor ready", new Color32(129, 255, 210, 255), .12f, .3f, .35f);
            ringBlocked = MakeMaterial("Cursor blocked", new Color32(255, 175, 104, 255), .15f, .25f, .3f);

            for (int i = 0; i < colored.Length; i++)
            {
                colored[i] = MakeMaterial(DockNames[i], DockColors[i], .31f, .45f, .24f);
                BuildDock(i);
            }
            BuildRobot();
            BuildArm();

            speaker = gameObject.AddComponent<AudioSource>();
            speaker.playOnAwake = false;
            speaker.spatialBlend = 0f;
            speaker.volume = .45f;
            startSound = Tone("Start", 500f, 900f, .30f);
            grabSound = Tone("Grip", 392f, 590f, .11f);
            sortSound = Tone("Sort", 660f, 990f, .24f);
            missSound = Tone("Check color", 240f, 150f, .17f);
        }

        private void BuildCameraAndLight()
        {
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(.50f, .53f, .55f);
            var sun = new GameObject("Workshop key", typeof(Light)).GetComponent<Light>();
            sun.transform.SetParent(level);
            sun.transform.rotation = Quaternion.Euler(48f, -33f, 0f);
            sun.type = LightType.Directional;
            sun.color = new Color(1f, .96f, .89f);
            sun.intensity = 1.06f;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = .64f;

            var fill = new GameObject("Cool fill", typeof(Light)).GetComponent<Light>();
            fill.transform.SetParent(level);
            fill.transform.rotation = Quaternion.Euler(32f, 145f, 0f);
            fill.type = LightType.Directional;
            fill.color = new Color(.71f, .80f, .91f);
            fill.intensity = .33f;

            viewCamera = new GameObject("Workshop camera", typeof(Camera), typeof(AudioListener)).GetComponent<Camera>();
            viewCamera.transform.SetParent(level);
            // The player and robot look toward +Z. The camera sees the robot's back.
            viewCamera.transform.position = new Vector3(0f, 14.6f, -12.8f);
            viewCamera.transform.LookAt(new Vector3(0f, 0f, -.72f));
            viewCamera.orthographic = true;
            viewCamera.clearFlags = CameraClearFlags.SolidColor;
            viewCamera.backgroundColor = new Color32(24, 27, 27, 255);
            viewCamera.nearClipPlane = .1f;
            viewCamera.farClipPlane = 80f;
            ResizeCamera();
        }

        private void ResizeCamera()
        {
            playerViewWidth = Screen.width;
            playerViewHeight = Screen.height;
            float aspect = Screen.width / Mathf.Max(1f, Screen.height);
            viewCamera.orthographicSize = Mathf.Max(5.35f, 6.65f / aspect);
        }

        private void BuildDock(int index)
        {
            Transform dock = Child(DockNames[index], level);
            dock.localPosition = DockPositions[index];
            Shape("Socket foundation", PrimitiveType.Cylinder, dock, dark, new Vector3(0f, .055f, 0f),
                new Vector3(1.66f, .055f, 1.66f));
            Shape("Color strip", PrimitiveType.Cylinder, dock, colored[index], new Vector3(0f, .119f, 0f),
                new Vector3(1.54f, .017f, 1.54f));
            Shape("Socket well", PrimitiveType.Cylinder, dock, dark, new Vector3(0f, .142f, 0f),
                new Vector3(1.38f, .017f, 1.38f));
            Shape("Pickup icon", CellShape(index), dock, colored[index], new Vector3(0f, .18f, 0f),
                new Vector3(.28f, .06f, .28f), Quaternion.Euler(0f, 45f, 0f));
            for (int i = 0; i < 3; i++)
            {
                float a = (i - 1) * 19f;
                var rim = Quaternion.Euler(0f, a, 0f) * new Vector3(0f, .16f, .7f);
                Shape("Socket contact", PrimitiveType.Cube, dock, metal, rim, new Vector3(.13f, .09f, .16f),
                    Quaternion.Euler(0f, a, 0f));
            }
        }

        private void BuildRobot()
        {
            Transform robot = Child("Arm controller", level);
            robot.localRotation = Quaternion.Euler(0f, 180f, 0f);
            Shape("Base", PrimitiveType.Cylinder, robot, dark, new Vector3(0f, .12f, 0f),
                new Vector3(1.78f, .12f, 1.78f));
            Shape("Pivot light", PrimitiveType.Cylinder, robot, armLight, new Vector3(0f, .25f, 0f),
                new Vector3(1.54f, .019f, 1.54f));
            Shape("Base collar", PrimitiveType.Cylinder, robot, metal, new Vector3(0f, .36f, 0f),
                new Vector3(1.34f, .12f, 1.34f));
            Shape("Body", PrimitiveType.Sphere, robot, white, new Vector3(0f, .7f, -.06f),
                new Vector3(1.03f, 1.04f, 1.17f));
            Shape("Visor", PrimitiveType.Sphere, robot, dark, new Vector3(0f, .98f, -.39f),
                new Vector3(.85f, .47f, .58f));
            for (int side = -1; side <= 1; side += 2)
            {
                Shape("Visor light", PrimitiveType.Sphere, robot, armLight, new Vector3(side * .17f, 1.02f, -.65f),
                    new Vector3(.123f, .11f, .07f));
                Shape("Side cap", PrimitiveType.Sphere, robot, accent, new Vector3(side * .48f, .67f, -.04f),
                    new Vector3(.21f, .4f, .38f));
                Shape("Harness pad", PrimitiveType.Cube, robot, metal, new Vector3(side * .25f, .91f, .42f),
                    new Vector3(.28f, .28f, .13f), Quaternion.Euler(0f, side * 24f, side * -10f));
            }
            Shape("Tail mounting bearing", PrimitiveType.Sphere, robot, dark, new Vector3(0f, .83f, .43f),
                new Vector3(.55f, .48f, .48f));
        }

        private void BuildArm()
        {
            for (int i = 0; i < shafts.Length; i++)
            {
                shafts[i] = Shape("Telescoping shaft", PrimitiveType.Cylinder, level, metal,
                    Vector3.zero, Vector3.one);
                shells[i] = Shape("Arm segment armor", PrimitiveType.Cylinder, level, i % 2 == 0 ? white : accent,
                    Vector3.zero, Vector3.one);
                joints[i] = Shape("Arm joint", PrimitiveType.Sphere, level, dark, Vector3.zero,
                    Vector3.one * (.42f - i * .039f));
            }

            tipModel = Child("Gripper", level);
            Shape("Gripper body", PrimitiveType.Sphere, tipModel, dark, Vector3.zero, new Vector3(.43f, .35f, .51f));
            Shape("Gripper indicator", PrimitiveType.Sphere, tipModel, armLight, new Vector3(0f, .135f, .03f),
                new Vector3(.19f, .09f, .22f));
            for (int i = 0; i < 2; i++)
            {
                claws[i] = Child("Claw", tipModel);
                Shape("Jaw", PrimitiveType.Cube, claws[i], white, new Vector3(0f, -.08f, .16f),
                    new Vector3(.085f, .17f, .36f));
                Shape("Jaw contact", PrimitiveType.Cube, claws[i], accent, new Vector3(0f, -.09f, .31f),
                    new Vector3(.12f, .14f, .10f));
            }
            targetRing = Child("Aim cursor", level);
            ringRenderer = CreateRing().GetComponent<MeshRenderer>();
        }

        private Transform CreateRing()
        {
            const int edges = 48;
            var vertices = new Vector3[edges * 2];
            var indices = new int[edges * 6];
            for (int i = 0; i < edges; i++)
            {
                float angle = 2f * Mathf.PI * i / edges;
                var d = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                vertices[2 * i] = d * .67f;
                vertices[2 * i + 1] = d * .72f;
                int a = 2 * i;
                int b = 2 * ((i + 1) % edges);
                int p = 6 * i;
                indices[p] = a;
                indices[p + 1] = b + 1;
                indices[p + 2] = a + 1;
                indices[p + 3] = a;
                indices[p + 4] = b;
                indices[p + 5] = b + 1;
            }
            var mesh = new Mesh { name = "Gripper cursor", vertices = vertices, triangles = indices };
            mesh.RecalculateNormals();
            resources.Add(mesh);
            targetRing.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            targetRing.gameObject.AddComponent<MeshRenderer>().sharedMaterial = ringIdle;
            return targetRing;
        }

        private void Update()
        {
            if (Screen.width != playerViewWidth || Screen.height != playerViewHeight)
                ResizeCamera();

            bool usingBody = !mouseMode && enteredBodyMode;
            bool hasBodyPose = usingBody && imu.HasFreshYaw;
            float screenYaw = hasBodyPose ? -imu.YawDegrees : 0f;
            if (hasBodyPose)
            {
                float turnFraction = Mathf.Clamp01(Mathf.Abs(screenYaw) / WaistYawForFullTail);
                float tailFraction = (Mathf.Exp(TailYawCurveExponent * turnFraction) - 1f)
                    / (Mathf.Exp(TailYawCurveExponent) - 1f);
                yawTarget = Mathf.Sign(screenYaw) * MaxYaw * tailFraction;
                float torsoTilt = imu.ForwardTiltDegrees;
                if (torsoTilt < 0f)
                    torsoTilt *= BackbendReachSensitivity;
                float torso = Mathf.InverseLerp(10f, -12f, torsoTilt);
                reachTarget = Mathf.Lerp(MinReach, MaxReach, torso);
            }
            else if (mouseMode)
            {
                AimWithMouse();
            }

            float response = 1f - Mathf.Exp(-Time.unscaledDeltaTime * 12f);
            yaw = Mathf.Lerp(yaw, yawTarget, response);
            reach = Mathf.Lerp(reach, reachTarget, response);
            imu.Tick(usingBody && !finished && Application.isFocused, yaw);
            UpdateArm();

            if (finished)
                return;
            if (timerStarted && HasPlayInput() && !settingsOpen)
            {
                timeElapsed += Time.deltaTime;
                if (timeElapsed >= TimeLimit)
                {
                    timedOut = true;
                    Finish();
                    return;
                }
            }

            if (usingBody)
            {
                bool canUseBody = hasBodyPose && !settingsOpen && Application.isFocused && Time.timeScale > 0f;
                if (!timerStarted)
                {
                    if (canUseBody) UpdateStartSwing(screenYaw);
                    else ResetStartSwing();
                }
                UpdateDwell(canUseBody && timerStarted && delayedWave < 0, Time.unscaledTimeAsDouble);
            }
            else if (mouseMode && PointerOverArena() && Input.GetMouseButtonDown(0))
            {
                UpdateArm();
                if (carried == null) Grab(); else Drop();
                armClose = carried != null;
            }

            if (carried != null)
                carried.Model.localPosition = TipPosition + Vector3.down * .32f;
            SetCursorMaterial();
        }

        private bool HasPlayInput() => mouseMode || (enteredBodyMode && imu.HasFreshYaw);

        private void UpdateStartSwing(float heading)
        {
            if (Mathf.Abs(heading) <= StartCenterDegrees)
            {
                startCenterSeen = true;
                return;
            }
            if (!startCenterSeen || Mathf.Abs(heading) < StartSwingDegrees) return;

            startCenterSeen = false;
            int side = heading < 0f ? -1 : 1;
            if (side == lastSwingSide) return;
            lastSwingSide = side;
            if (++startSwings < StartSwingCount) return;

            timerStarted = true;
            speaker.PlayOneShot(startSound);
            Say("スタート！ セルに先端を合わせてください。");
        }

        private void ResetStartSwing()
        {
            startSwings = 0;
            lastSwingSide = 0;
            startCenterSeen = false;
        }

        private void UpdateDwell(bool canInteract, double now)
        {
            Cell candidate = null;
            if (canInteract)
            {
                if (carried == null) candidate = NearestCell();
                else if (NearestDock() == carried.ColorIndex) candidate = carried;
            }
            if (candidate == null)
            {
                ResetDwell();
                return;
            }

            if (candidate != dwellTarget || now - dwellUpdatedAt >= DwellFrameGapSeconds)
            {
                dwellTarget = candidate;
                dwellStartedAt = now;
            }
            dwellUpdatedAt = now;
            double elapsed = now - dwellStartedAt;
            dwellProgress = Mathf.Clamp01((float)(elapsed / DwellSeconds));
            if (elapsed < DwellSeconds) return;

            ResetDwell();
            if (carried == null) Grab(); else Drop();
            armClose = carried != null;
        }

        private void ResetDwell()
        {
            dwellTarget = null;
            dwellProgress = 0f;
        }

        private bool PointerOverArena() =>
            Input.mousePosition.x >= 0f && Input.mousePosition.x < Screen.width &&
            Input.mousePosition.y >= 0f && Input.mousePosition.y < Screen.height && !PointerOverHud();

        private void AimWithMouse()
        {
            if (!PointerOverArena()) return;
            var ray = viewCamera.ScreenPointToRay(Input.mousePosition);
            var floor = new Plane(Vector3.up, Vector3.zero);
            if (!floor.Raycast(ray, out float distance)) return;
            Vector3 p = ray.GetPoint(distance);
            yawTarget = Mathf.Clamp(Mathf.Atan2(p.x, -p.z) * Mathf.Rad2Deg, -MaxYaw, MaxYaw);
            reachTarget = Mathf.Clamp(new Vector2(p.x, p.z).magnitude, MinReach, MaxReach);
            if (Input.GetMouseButtonDown(0))
            {
                yaw = yawTarget;
                reach = reachTarget;
            }
        }

        private void UpdateArm()
        {
            Vector3 direction = TailDirection(yaw);
            Vector3 p0 = new Vector3(0f, .83f, -.43f);
            Vector3 p1 = new Vector3(0f, 1.37f, -1.1f);
            Vector3 p2 = direction * (reach * .64f) + Vector3.up * 1.56f;
            Vector3 p3 = direction * reach + Vector3.up * .73f;
            for (int i = 0; i < armNodes.Length; i++)
            {
                float t = i / 4f;
                float s = 1f - t;
                armNodes[i] = s * s * s * p0 + 3f * s * s * t * p1 + 3f * s * t * t * p2 + t * t * t * p3;
            }
            for (int i = 0; i < shafts.Length; i++)
            {
                Vector3 a = armNodes[i];
                Vector3 b = armNodes[i + 1];
                Vector3 delta = b - a;
                float diameter = .32f - .047f * i;
                var rotation = Quaternion.FromToRotation(Vector3.up, delta);
                shafts[i].SetLocalPositionAndRotation((a + b) * .5f, rotation);
                shafts[i].localScale = new Vector3(diameter * .56f, delta.magnitude * .52f, diameter * .56f);
                shells[i].SetLocalPositionAndRotation(Vector3.Lerp(a, b, .44f), rotation);
                shells[i].localScale = new Vector3(diameter, delta.magnitude * .30f, diameter);
                joints[i].localPosition = b;
            }
            tipModel.SetLocalPositionAndRotation(p3, Quaternion.LookRotation(direction, Vector3.up));
            for (int i = 0; i < 2; i++)
            {
                int sign = i == 0 ? -1 : 1;
                claws[i].localPosition = new Vector3(sign * (armClose ? .09f : .18f), 0f, .055f);
                claws[i].localRotation = Quaternion.Euler(0f, sign * (armClose ? -9f : 14f), 0f);
            }
            targetRing.localPosition = new Vector3(p3.x, .045f, p3.z);
        }

        // Positive game yaw points to screen-right on the rear half of the arena.
        private static Vector3 TailDirection(float degrees)
        {
            float radians = degrees * Mathf.Deg2Rad;
            return new Vector3(Mathf.Sin(radians), 0f, -Mathf.Cos(radians));
        }

        private static float GroundDistance(Vector3 a, Vector3 b) =>
            new Vector2(a.x - b.x, a.z - b.z).magnitude;

        private Cell NearestCell()
        {
            Cell bestCell = null;
            float nearest = GripRadius;
            foreach (Cell cell in cells)
            {
                if (cell == null || cell.Sorted) continue;
                float distance = GroundDistance(TipPosition, cell.Model.localPosition);
                if (distance < nearest)
                {
                    nearest = distance;
                    bestCell = cell;
                }
            }
            return bestCell;
        }

        private int NearestDock()
        {
            for (int i = 0; i < DockPositions.Length; i++)
                if (GroundDistance(TipPosition, DockPositions[i]) < DockRadius) return i;
            return -1;
        }

        private void SetCursorMaterial()
        {
            if (carried == null)
                ringRenderer.sharedMaterial = (enteredBodyMode && !timerStarted) || NearestCell() == null ? ringIdle : ringReady;
            else
            {
                int dock = NearestDock();
                ringRenderer.sharedMaterial = dock < 0 ? ringIdle : dock == carried.ColorIndex ? ringReady : ringBlocked;
            }
        }

        private void Grab()
        {
            carried = NearestCell();
            if (carried == null)
            {
                Say("先端をセルの近くに合わせてください。");
                return;
            }
            timerStarted = true;
            speaker.PlayOneShot(grabSound);
            Say(DockNames[carried.ColorIndex] + "の受け口へ");
        }

        private void Drop()
        {
            Cell item = carried;
            carried = null;
            int dock = NearestDock();
            if (dock != item.ColorIndex)
            {
                item.Model.localPosition = item.Home;
                speaker.PlayOneShot(missSound);
                Say(dock < 0 ? "セルを元の位置に戻しました。" : DockNames[item.ColorIndex] + "の受け口に入れてください。");
                return;
            }
            item.Sorted = true;
            item.Model.localPosition = DockPositions[dock] + Vector3.up * .29f;
            sorted++;
            speaker.PlayOneShot(sortSound);
            Say("仕分け成功");
            if (sorted == Waves * cells.Length)
            {
                Finish();
                return;
            }
            if (sorted % cells.Length == 0)
            {
                int nextWave = wave + 1;
                delayedWave = nextWave;
                waveAt = Time.unscaledTime + .55f;
                Say("次のセルが届きます。");
            }
        }

        private int delayedWave = -1;
        private float waveAt;

        private void LateUpdate()
        {
            if (!finished && delayedWave >= 0 && Time.unscaledTime >= waveAt)
            {
                int next = delayedWave;
                delayedWave = -1;
                SpawnWave(next);
            }
        }

        private void SpawnWave(int index)
        {
            ResetDwell();
            wave = index;
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i] != null)
                {
                    cells[i].Model.gameObject.SetActive(false);
                    Destroy(cells[i].Model.gameObject);
                }
                float cellReach = i == 1 ? YellowCellReach : CellReach;
                Vector3 home = TailDirection(TokenAngles[index, i]) * cellReach + Vector3.up * .29f;
                Transform model = Child("Salvage cell", level);
                model.localPosition = home;
                Shape("Cell frame", PrimitiveType.Cylinder, model, dark, new Vector3(0f, -.04f, 0f),
                    new Vector3(.62f, .14f, .62f));
                Shape("Cell light", CellShape(i), model, colored[i], new Vector3(0f, .115f, 0f),
                    new Vector3(.45f, .31f, .45f), Quaternion.Euler(0f, 45f, 0f));
                Shape("Cell highlight", PrimitiveType.Sphere, model, white, new Vector3(0f, .25f, 0f),
                    new Vector3(.11f, .07f, .11f));
                cells[i] = new Cell { ColorIndex = i, Model = model, Home = home };
            }
        }

        private void ResetGame()
        {
            imu.SetHaptics(false);
            timerStarted = false;
            ResetStartSwing();
            timeElapsed = 0f;
            sorted = 0;
            finished = false;
            timedOut = false;
            carried = null;
            delayedWave = -1;
            armClose = false;
            SpawnWave(0);
            Say("セルをつかみ、同じ色の受け口で離します。");
        }

        private void Finish()
        {
            finished = true;
            ResetDwell();
            imu.SetHaptics(false);
            if (!timedOut && (best <= 0f || timeElapsed < best))
            {
                best = timeElapsed;
                PlayerPrefs.SetFloat("TailArmWorkshop.BestSeconds", best);
                PlayerPrefs.Save();
            }
        }

        private void EnterBodyMode()
        {
            mouseMode = false;
            enteredBodyMode = true;
            ResetDwell();
            if (!imu.IsConnected) imu.Connect(port);
        }

        private void EnterMouseMode()
        {
            mouseMode = true;
            enteredBodyMode = false;
            ResetStartSwing();
            ResetDwell();
            imu.SetHaptics(false);
            imu.Disconnect();
            Say("マウスで先端を動かし、クリックでつかむ・離す。");
        }

        private void OnApplicationFocus(bool focused)
        {
            if (focused) return;
            ResetDwell();
            ResetStartSwing();
            imu.SetHaptics(false, "ゲーム画面が非アクティブになりました。");
        }

        private void OnApplicationPause(bool paused)
        {
            if (!paused) return;
            ResetDwell();
            ResetStartSwing();
        }

        private void OnDisable()
        {
            ResetDwell();
            imu.SetHaptics(false);
            imu.Disconnect();
        }

        private void OnDestroy()
        {
            imu.Dispose();
            foreach (UnityEngine.Object resource in resources)
                if (resource != null) Destroy(resource);
        }

        private void Say(string message)
        {
            notice = message;
            noticeUntil = Time.unscaledTime + 3f;
        }

        private Material MakeMaterial(string name, Color color, float metallic, float smoothness, float emission = 0f)
        {
            var shader = Shader.Find("Standard");
            var material = new Material(shader) { name = name, color = color };
            material.SetFloat("_Metallic", metallic);
            material.SetFloat("_Glossiness", smoothness);
            if (emission > 0f)
            {
                material.EnableKeyword("_EMISSION");
                material.SetColor("_EmissionColor", color * emission);
            }
            resources.Add(material);
            return material;
        }

        private static Transform Child(string name, Transform parent)
        {
            Transform child = new GameObject(name).transform;
            child.SetParent(parent, false);
            return child;
        }

        private static Transform Shape(string name, PrimitiveType primitive, Transform parent, Material material,
            Vector3 position, Vector3 scale, Quaternion rotation = default)
        {
            GameObject part = GameObject.CreatePrimitive(primitive);
            part.name = name;
            part.transform.SetParent(parent, false);
            part.transform.localPosition = position;
            part.transform.localScale = scale;
            part.transform.localRotation = rotation == default ? Quaternion.identity : rotation;
            part.GetComponent<MeshRenderer>().sharedMaterial = material;
            Collider collider = part.GetComponent<Collider>();
            if (collider != null) Destroy(collider);
            return part.transform;
        }

        private static PrimitiveType CellShape(int index) =>
            index == 0 ? PrimitiveType.Cylinder : index == 1 ? PrimitiveType.Cube : PrimitiveType.Sphere;

        private AudioClip Tone(string name, float firstHz, float lastHz, float duration)
        {
            const int rate = 22050;
            var samples = new float[Mathf.RoundToInt(rate * duration)];
            float phase = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float normalized = i / (float)samples.Length;
                phase += 2f * Mathf.PI * Mathf.Lerp(firstHz, lastHz, normalized) / rate;
                float envelope = Mathf.Min(1f, 70f * normalized) * Mathf.Pow(1f - normalized, 2.1f);
                samples[i] = .45f * Mathf.Sin(phase) * envelope;
            }
            var clip = AudioClip.Create(name, samples.Length, 1, rate, false);
            clip.SetData(samples, 0);
            resources.Add(clip);
            return clip;
        }
    }
}

