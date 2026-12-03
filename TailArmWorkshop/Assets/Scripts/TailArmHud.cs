using UnityEngine;

namespace TailArmWorkshop
{
    public sealed partial class TailArmGame
    {
        private static readonly Color HudInk = new Color32(27, 26, 23, 255);
        private static readonly Color HudPlate = new Color32(28, 26, 23, 232);
        private static readonly Color HudRule = new Color32(95, 90, 78, 255);
        private static readonly Color HudText = new Color32(243, 238, 225, 255);
        private static readonly Color HudMuted = new Color32(190, 182, 164, 255);
        private static readonly Color HudGold = new Color32(234, 188, 71, 255);

        private bool settingsOpen = true;
        private int hudTransitionFrame = -1;
        private Font uiFont;
        private GUIStyle titleStyle;
        private GUIStyle headingStyle;
        private GUIStyle bodyStyle;
        private GUIStyle noticeStyle;
        private GUIStyle smallStyle;
        private GUIStyle statusStyle;
        private GUIStyle metricStyle;
        private GUIStyle clockStyle;
        private GUIStyle clockWarningStyle;
        private GUIStyle buttonStyle;
        private GUIStyle primaryStyle;
        private GUIStyle portStyle;
        private GUIStyle binStyle;

        private readonly struct HudLayout
        {
            public readonly float Scale;
            public readonly float Width;
            public readonly float Height;

            public HudLayout(int width, int height)
            {
                Scale = Mathf.Min(width / 1280f, height / 900f);
                Width = width / Scale;
                Height = height / Scale;
            }

            public Rect Tag => new Rect(28f, 28f, 238f, 46f);
            public Rect Score => new Rect((Width - 420f) * .5f, 22f, 420f, 90f);
            public Rect Settings => new Rect(Width - 172f, 28f, 144f, 46f);
            public Rect Notice => new Rect((Width - 580f) * .5f, Height - 66f, 580f, 41f);
            public Rect Panel => new Rect((Width - 528f) * .5f, (Height - 472f) * .5f, 528f, 472f);
            public Rect Results => new Rect((Width - 450f) * .5f, (Height - 215f) * .5f, 450f, 215f);
        }

        private bool PointerOverHud()
        {
            if (settingsOpen || finished || hudTransitionFrame == Time.frameCount) return true;
            if (Screen.width < 1 || Screen.height < 1) return false;

            var layout = new HudLayout(Screen.width, Screen.height);
            Vector3 mouse = Input.mousePosition;
            var point = new Vector2(mouse.x / layout.Scale, (Screen.height - mouse.y) / layout.Scale);
            return layout.Settings.Contains(point) || layout.Score.Contains(point) ||
                   layout.Tag.Contains(point) || layout.Notice.Contains(point);
        }

        private void OnGUI()
        {
            if (viewCamera == null || Screen.width < 1 || Screen.height < 1) return;
            InitInterface();
            var layout = new HudLayout(Screen.width, Screen.height);
            Matrix4x4 savedMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(layout.Scale, layout.Scale, 1f));
            try
            {
                DrawDockLabels(layout);
                DrawHeader(layout);
                if (settingsOpen)
                    DrawSettings(layout);
                else if (finished)
                    DrawResults(layout);
                else
                {
                    DrawDwellProgress(layout);
                    DrawGameNotice(layout.Notice);
                }
            }
            finally
            {
                GUI.matrix = savedMatrix;
            }
        }

        private void InitInterface()
        {
            if (titleStyle != null) return;
            uiFont = Font.CreateDynamicFontFromOSFont(new[] { "Yu Gothic UI", "Meiryo", "MS Gothic" }, 20);
            if (uiFont != null) resources.Add(uiFont);

            titleStyle = Label(29, HudText, FontStyle.Bold);
            headingStyle = Label(20, HudText, FontStyle.Bold);
            bodyStyle = Label(18, HudText);
            noticeStyle = Label(17, HudText);
            noticeStyle.alignment = TextAnchor.MiddleCenter;
            smallStyle = Label(15, HudMuted);
            statusStyle = Label(16, HudMuted);
            statusStyle.wordWrap = true;
            metricStyle = Label(26, HudText, FontStyle.Bold);
            binStyle = Label(15, HudText, FontStyle.Bold);
            binStyle.alignment = TextAnchor.MiddleCenter;
            portStyle = Label(20, HudText, FontStyle.Bold);
            portStyle.alignment = TextAnchor.MiddleCenter;

            Font numbers = Font.CreateDynamicFontFromOSFont(new[] { "Bahnschrift", "Segoe UI" }, 44);
            if (numbers != null) resources.Add(numbers);
            clockStyle = Label(48, HudText, FontStyle.Bold);
            if (numbers != null) clockStyle.font = numbers;
            clockWarningStyle = new GUIStyle(clockStyle);
            clockWarningStyle.normal.textColor = HudGold;

            buttonStyle = ButtonStyle(new Color32(52, 49, 42, 255), new Color32(73, 68, 56, 255),
                new Color32(92, 84, 65, 255), HudText);
            primaryStyle = ButtonStyle(HudGold, new Color32(246, 204, 91, 255),
                new Color32(215, 174, 58, 255), HudInk);
        }

        private GUIStyle Label(int size, Color color, FontStyle weight = FontStyle.Normal)
        {
            var style = new GUIStyle(GUI.skin.label)
            {
                font = uiFont,
                fontSize = size,
                fontStyle = weight,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset()
            };
            style.normal.textColor = color;
            return style;
        }

        private GUIStyle ButtonStyle(Color background, Color hover, Color active, Color foreground)
        {
            var style = new GUIStyle(GUI.skin.button)
            {
                font = uiFont,
                fontSize = 17,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                clipping = TextClipping.Clip,
                padding = new RectOffset(4, 4, 0, 0),
                border = new RectOffset()
            };
            style.normal.background = Solid(background);
            style.hover.background = Solid(hover);
            style.active.background = Solid(active);
            style.focused.background = style.normal.background;
            style.normal.textColor = foreground;
            style.hover.textColor = foreground;
            style.active.textColor = foreground;
            style.focused.textColor = foreground;
            return style;
        }

        private Texture2D Solid(Color color)
        {
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixel(0, 0, color);
            texture.Apply();
            resources.Add(texture);
            return texture;
        }

        private static void Fill(Rect area, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = previous;
        }

        private static void Caption(float x, float y, float width, float height, string text, GUIStyle style) =>
            GUI.Label(new Rect(x, y, width, height), text, style);

        private bool HudButton(Rect area, string caption, bool enabled = true, bool primary = false)
        {
            bool previous = GUI.enabled;
            GUI.enabled = previous && enabled;
            bool clicked = GUI.Button(area, caption, primary ? primaryStyle : buttonStyle);
            GUI.enabled = previous;
            return clicked;
        }

        private void DrawHeader(HudLayout layout)
        {
            Rect tag = layout.Tag;
            Fill(tag, HudPlate);
            Fill(new Rect(tag.x, tag.y, 3f, tag.height), HudGold);
            Caption(tag.x + 15f, tag.y, tag.width - 19f, tag.height, "テイルアーム工房", headingStyle);

            Rect score = layout.Score;
            Fill(score, HudPlate);
            Fill(new Rect(score.x, score.y, score.width, 1f), HudRule);
            int seconds = Mathf.CeilToInt(Mathf.Max(0f, TimeLimit - timeElapsed));
            Caption(score.x + 17f, score.y + 8f, 132f, 19f, "残り時間", smallStyle);
            Caption(score.x + 14f, score.y + 27f, 143f, 54f,
                $"{seconds / 60:00}:{seconds % 60:00}", seconds <= 15 ? clockWarningStyle : clockStyle);
            Fill(new Rect(score.x + 162f, score.y + 16f, 1f, 57f), HudRule);
            Caption(score.x + 185f, score.y + 14f, 100f, 22f, "回収", smallStyle);
            Caption(score.x + 185f, score.y + 33f, 105f, 39f, $"{sorted} / {Waves * cells.Length}", metricStyle);
            Caption(score.x + 302f, score.y + 14f, 104f, 22f, "ウェーブ", smallStyle);
            Caption(score.x + 302f, score.y + 33f, 104f, 39f, $"{wave + 1} / {Waves}", metricStyle);

            if (!settingsOpen && HudButton(layout.Settings, "操作設定"))
            {
                ResetDwell();
                ResetStartSwing();
                settingsOpen = true;
            }
        }

        private void DrawDockLabels(HudLayout layout)
        {
            for (int i = 0; i < DockPositions.Length; i++)
            {
                Vector3 position = viewCamera.WorldToScreenPoint(DockPositions[i] + new Vector3(0f, 0f, 1.25f));
                if (position.z <= 0f) continue;
                float x = position.x / layout.Scale;
                float y = (Screen.height - position.y) / layout.Scale;
                var tag = new Rect(x - 44f, y - 24f, 88f, 24f);
                Fill(tag, HudPlate);
                Fill(new Rect(tag.x + 7f, tag.y + 8f, 3f, 8f), DockColors[i]);
                Caption(tag.x + 12f, tag.y, tag.width - 15f, tag.height, DockNames[i], binStyle);
            }
        }

        private void DrawDwellProgress(HudLayout layout)
        {
            if (dwellProgress <= 0f) return;
            Vector3 position = viewCamera.WorldToScreenPoint(targetRing.position);
            if (position.z <= 0f) return;

            const int segments = 6;
            const float step = 9f;
            float x = position.x / layout.Scale - (segments * step - 2f) * .5f;
            float y = (Screen.height - position.y) / layout.Scale + 26f;
            Fill(new Rect(x - 3f, y - 3f, segments * step + 4f, 11f), HudPlate);
            for (int i = 0; i < segments; i++)
            {
                float segmentX = x + i * step;
                float fraction = Mathf.Clamp01(dwellProgress * segments - i);
                Fill(new Rect(segmentX, y, 7f, 5f), HudRule);
                if (fraction > 0f)
                    Fill(new Rect(segmentX, y, 7f * fraction, 5f), HudGold);
            }
        }

        private void DrawGameNotice(Rect area)
        {
            string line;
            float noticeRemaining = noticeUntil - Time.unscaledTime;
            string interruption = imu.HapticInterruption;
            if (enteredBodyMode && !timerStarted && imu.HasFreshYaw)
                line = startSwings == 0 ? "正面から腰を左右に1往復してスタート" :
                    $"次は{(lastSwingSide < 0 ? "右" : "左")}へ腰をひねる　{startSwings} / {StartSwingCount}";
            else if (!mouseMode && interruption != null)
                line = "触覚停止　" + interruption;
            else if (!mouseMode && !imu.HasFreshYaw)
                line = imu.IsConnected ? "操作設定で正面を記録" : "操作設定からNanoに接続";
            else if (noticeRemaining > 0f)
                line = notice;
            else if (carried != null)
                line = DockNames[carried.ColorIndex] + (mouseMode ? "の受け口でクリック" : "の受け口に1秒合わせて離す");
            else
                line = mouseMode ? "マウスで照準・クリックでつかむ" : "セルに先端を1秒合わせてつかむ";

            Fill(area, HudPlate);
            Fill(new Rect(area.x, area.y, 3f, area.height), HudGold);
            Caption(area.x + 12f, area.y, area.width - 24f, area.height, line, noticeStyle);
        }

        private void DrawSettings(HudLayout layout)
        {
            Fill(new Rect(0f, 0f, layout.Width, layout.Height), new Color32(17, 16, 13, 135));
            Rect panel = layout.Panel;
            Fill(panel, HudInk);
            Fill(new Rect(panel.x, panel.y, panel.width, 3f), HudGold);
            float x = panel.x + 28f;
            float y = panel.y;
            float width = panel.width - 56f;

            Caption(x, y + 16f, 312f, 40f, "操作設定", titleStyle);
            if (HudButton(new Rect(x + width - 85f, y + 18f, 85f, 36f), "閉じる"))
                CloseSettings();
            Fill(new Rect(x, y + 69f, width, 1f), HudRule);

            Caption(x, y + 78f, 100f, 28f, "腰IMU", headingStyle);
            Caption(x + 105f, y + 78f, width - 105f, 28f, "正面を記録し、腰を左右に振って開始", smallStyle);
            bool connected = imu.IsConnected;
            bool ready = connected && imu.HasFreshYaw;
            if (HudButton(new Rect(x, y + 115f, 40f, 43f), "−", !connected)) StepPort(-1);
            var portArea = new Rect(x + 45f, y + 115f, 91f, 43f);
            Fill(portArea, HudPlate);
            GUI.Label(portArea, port, portStyle);
            if (HudButton(new Rect(x + 141f, y + 115f, 40f, 43f), "+", !connected)) StepPort(1);
            if (HudButton(new Rect(x + 197f, y + 115f, width - 197f, 43f),
                connected ? "切断" : "Nanoに接続", primary: !connected))
            {
                if (connected) imu.Disconnect();
                else EnterBodyMode();
            }
            string interruption = imu.HapticInterruption;
            Caption(x, y + 165f, width, 48f, interruption == null ? imu.Status : "触覚停止　" + interruption, statusStyle);

            const float halfRow = 229f;
            if (HudButton(new Rect(x, y + 216f, halfRow, 43f), "正面を記録", connected, connected && !ready))
            {
                imu.SetHaptics(false);
                imu.Calibrate();
                Say("正面を向いたまま静止してください。");
            }
            if (HudButton(new Rect(x + width - halfRow, y + 216f, halfRow, 43f), "腰IMUで遊ぶ", ready, ready))
            {
                EnterBodyMode();
                CloseSettings();
            }

            Fill(new Rect(x, y + 280f, width, 1f), HudRule);
            Caption(x, y + 289f, width, 26f, "腰の触覚", headingStyle);
            bool feedback = imu.IsHapticsRequested || imu.IsHapticsActive;
            bool canEnableFeedback = enteredBodyMode && !mouseMode && ready && !finished;
            if (HudButton(new Rect(x, y + 324f, halfRow, 41f), feedback ? "触覚連動を停止" : "触覚連動を開始",
                feedback || canEnableFeedback))
            {
                imu.SetHaptics(!feedback);
            }
            string feedbackStatus = feedback ? "応答待ち" : "停止中";
            if (imu.IsHapticsActive)
                feedbackStatus = "連動中";
            Caption(x + halfRow + 15f, y + 324f, width - halfRow - 15f, 41f, feedbackStatus, smallStyle);

            Fill(new Rect(x, y + 385f, width, 1f), HudRule);
            if (HudButton(new Rect(x, y + 405f, halfRow, 43f), "マウスで試す"))
            {
                EnterMouseMode();
                CloseSettings();
            }
            if (HudButton(new Rect(x + width - halfRow, y + 405f, halfRow, 43f), "ゲームをリセット"))
                ResetGame();
        }

        private void CloseSettings()
        {
            settingsOpen = false;
            hudTransitionFrame = Time.frameCount;
        }

        private void StepPort(int change)
        {
            int number = int.Parse(port.Substring(3));
            port = "COM" + Mathf.Clamp(number + change, 1, 256);
        }

        private void DrawResults(HudLayout layout)
        {
            Fill(new Rect(0f, 0f, layout.Width, layout.Height), new Color32(17, 16, 13, 105));
            Rect panel = layout.Results;
            Fill(panel, HudInk);
            Fill(new Rect(panel.x, panel.y, panel.width, 3f), HudGold);
            float x = panel.x + 26f;
            Caption(x, panel.y + 19f, 398f, 42f, timedOut ? "作業時間終了" : "回収完了", titleStyle);
            Caption(x, panel.y + 74f, 398f, 31f, $"{sorted} / {Waves * cells.Length} 個を回収", metricStyle);
            if (!timedOut)
                Caption(x, panel.y + 110f, 398f, 25f, $"記録 {timeElapsed:0.0}秒　ベスト {best:0.0}秒", bodyStyle);
            if (HudButton(new Rect(x, panel.y + 151f, 398f, 43f), "もう一度", primary: true))
            {
                hudTransitionFrame = Time.frameCount;
                ResetGame();
            }
        }
    }
}

