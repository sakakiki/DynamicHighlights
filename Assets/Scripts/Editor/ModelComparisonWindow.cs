// =====================================================================
// ModelComparisonWindow.cs（エディタ拡張）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   メニュー「DynamicHighlights → 式の型を比較」で開くウィンドウです。
//   動的制御の3つの式（直線型・反比例型・2次型）を、同じ影響度 k（初期値 1）で並べて比べます。
//   Play も HMD も不要です。
//
//   表示するもの：
//     ① 数値の表      … 傾き s、下限に届く角速度、画面の向き v が動く量（揺れ・急停止の戻り）
//     ② s-ω グラフ    … 角速度ごとの傾き
//     ③ (v − r)-r グラフ … ある角速度のときの、頭の向きごとの「画面のズレ」
//     ④ 時間変化      … 同じ頭の動きを与えたときの、画面のズレ v − r と傾き s（シミュレーション）
//   「CSV に出力」で、②〜④のデータを ExperimentData/ に保存します（論文のグラフ作りに使えます）。
//
// 【(v − r) を描く理由】
//   v そのものを描くと3つの式の線がほとんど重なってしまうので、
//   「実際の向きからのズレ v − r」を描いて違いが見えるようにしています。
//
// 【他のファイルとの関係】
//   計算は Core/ModelComparison.cs、頭の動きのパターンは Debug/CameraCheckDriver.cs のものを使います。
//   設定ファイル（ExperimentConfig）の値を読むだけで、書き換えません。
// =====================================================================

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DynamicHighlights.Core;
using UnityEditor;
using UnityEngine;

namespace DynamicHighlights.EditorTools
{
    /// <summary>
    /// 動的制御の式の型を比べるウィンドウです。
    /// </summary>
    public class ModelComparisonWindow : EditorWindow
    {
        // 式ごとの線の色（ModelComparison.AllModels と同じ順）
        private static readonly Color[] ModelColors =
        {
            new Color(0.3f, 0.85f, 1f),   // 直線型：水色
            new Color(1f, 0.6f, 0.2f),    // 反比例型：橙
            new Color(0.55f, 1f, 0.45f),  // 2次型：緑
        };

        private static readonly Color FixedColor = new Color(0.85f, 0.85f, 0.85f); // 先行研究：白っぽい灰色
        private static readonly Color BackgroundColor = new Color(0.13f, 0.13f, 0.15f);

        private const float MaxGraphOmega = 180f; // s-ω グラフの右端 [度/秒]
        private const float GraphHeight = 200f;

        private ExperimentConfig _config;
        private float _influence = 1f;
        private float _phi = 45f;
        private WidthReference _widthReference;
        private float _omega = 120f;      // ③ のグラフの角速度
        private int _patternIndex = 2;    // ④ の頭の動き（初期値は「速く回して急停止」）
        private Vector2 _scroll;

        [MenuItem("DynamicHighlights/式の型を比較", priority = 11)]
        public static void Open()
        {
            var window = GetWindow<ModelComparisonWindow>("式の型を比較");
            window.minSize = new Vector2(620f, 600f);
            window.Show();
        }

        private void OnEnable()
        {
            FindConfig();
            if (_config != null)
            {
                _phi = _config.Phi;
                _widthReference = _config.widthReference;
            }
        }

        /// <summary>設定ファイルを探します（Project で選択中のものがあればそれ、無ければ最初に見つかったもの）。</summary>
        private void FindConfig()
        {
            _config = Selection.activeObject as ExperimentConfig;
            if (_config != null) return;
            string[] guids = AssetDatabase.FindAssets("t:ExperimentConfig");
            if (guids.Length > 0)
            {
                _config = AssetDatabase.LoadAssetAtPath<ExperimentConfig>(AssetDatabase.GUIDToAssetPath(guids[0]));
            }
        }

        private void OnGUI()
        {
            if (_config == null) FindConfig();
            if (_config == null)
            {
                EditorGUILayout.HelpBox("ExperimentConfig が見つかりません。先に「実験シーンを作成」を実行してください。", MessageType.Warning);
                return;
            }

            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            DrawSettings();
            ComparisonSettings settings = CurrentSettings();

            float minimum = HighlightMapping.MinimumValidSlope(_phi,
                HighlightMapping.EffectiveWidth(_widthReference, _config.W, _config.SRef, _config.SMin));
            if (_config.SMin <= minimum || !_config.IsValid(out _))
            {
                EditorGUILayout.HelpBox("この設定では制御関数が正しく作れない組み合わせがあります。設定ファイルを確認してください。", MessageType.Warning);
            }

            EditorGUILayout.Space(6);
            DrawMetrics(settings);
            EditorGUILayout.Space(8);
            DrawLegend();
            DrawSlopeGraph(settings);
            EditorGUILayout.Space(8);
            DrawOffsetGraph(settings);
            EditorGUILayout.Space(8);
            DrawSimulation(settings);

            EditorGUILayout.EndScrollView();
        }

        // =================================================================
        // 条件
        // =================================================================

        private void DrawSettings()
        {
            EditorGUILayout.LabelField("比べる条件", EditorStyles.boldLabel);
            _influence = EditorGUILayout.Slider("影響度 k（すべての型で同じ）", _influence, 0f, 1f);

            float[] angles = { _config.beyondPatternHighlightAngle, _config.Phi, _config.beforePatternHighlightAngle };
            string[] angleNames = angles.Select(a => $"{a:0.#}°").ToArray();
            int current = System.Array.FindIndex(angles, a => Mathf.Approximately(a, _phi));
            int selected = EditorGUILayout.Popup("見どころ方向 φ", Mathf.Max(0, current), angleNames);
            _phi = angles[selected];

            var references = (WidthReference[])System.Enum.GetValues(typeof(WidthReference));
            int reference = EditorGUILayout.Popup("幅の固定", (int)_widthReference,
                references.Select(ExperimentPlan.DescribeWidthReference).ToArray());
            _widthReference = references[reference];

            EditorGUILayout.LabelField(
                $"設定ファイルの値：w = {_config.W}°　s_ref = {_config.SRef}　s_min = {_config.SMin}　" +
                $"ω_std = {_config.OmegaStd}°/秒　L = {_config.L}　N = {_config.velocityFrameCount}",
                EditorStyles.wordWrappedMiniLabel);
        }

        private ComparisonSettings CurrentSettings()
        {
            return new ComparisonSettings
            {
                Phi = _phi,
                Width = _config.W,
                WidthReference = _widthReference,
                ReferenceSlope = _config.SRef,
                LowerLimit = _config.SMin,
                StandardOmega = _config.OmegaStd,
                BezierLength = _config.L,
                Influence = _influence,
            };
        }

        // =================================================================
        // ① 数値の表
        // =================================================================

        private void DrawMetrics(ComparisonSettings settings)
        {
            ModelMetrics[] metrics = ModelComparison.AllModels
                .Select(m => ModelComparison.Measure(settings, m)).ToArray();

            EditorGUILayout.LabelField("① 数値の比較", EditorStyles.boldLabel);
            DrawRow("項目", metrics.Select(m => ExperimentPlan.DescribeModel(m.Model)).ToArray(), EditorStyles.boldLabel);
            DrawRow("止まっているときの s", metrics.Select(m => m.SlopeAtZero.ToString("F3")).ToArray());
            DrawRow($"ω = {2f * settings.StandardOmega:0}°/秒 の s", metrics.Select(m => m.SlopeAtDouble.ToString("F3")).ToArray());
            DrawRow("下限 s_min に届く ω [°/秒]",
                metrics.Select(m => float.IsNaN(m.SaturationOmega) ? "届かない" : m.SaturationOmega.ToString("F1")).ToArray());
            DrawRow($"揺れ 0⇔{ModelComparison.StillJitterOmega:0}°/秒 で v が動く量",
                metrics.Select(m => $"{m.StillJitter:F2}°").ToArray());
            DrawRow($"揺れ ω_std∓{ModelComparison.StandardJitterRange:0}°/秒 で v が動く量",
                metrics.Select(m => $"{m.StandardJitter:F2}°").ToArray());
            DrawRow($"{ModelComparison.StopFromOmega:0}°/秒 から急停止して v が戻る量",
                metrics.Select(m => $"{m.StopDrift:F2}°").ToArray());
            EditorGUILayout.LabelField("v が動く量は、見どころ側のすべての向き r の中の最大値です。小さいほど画面が安定します。",
                EditorStyles.wordWrappedMiniLabel);
        }

        private static void DrawRow(string title, string[] values, GUIStyle style = null)
        {
            style = style ?? EditorStyles.label;
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(title, style, GUILayout.Width(270));
            foreach (string value in values) GUILayout.Label(value, style, GUILayout.Width(100));
            EditorGUILayout.EndHorizontal();
        }

        private static void DrawLegend()
        {
            EditorGUILayout.BeginHorizontal();
            for (int i = 0; i < ModelComparison.AllModels.Length; i++)
            {
                var style = new GUIStyle(EditorStyles.boldLabel);
                style.normal.textColor = ModelColors[i];
                GUILayout.Label("━ " + ExperimentPlan.DescribeModel(ModelComparison.AllModels[i]), style, GUILayout.Width(100));
            }
            var gray = new GUIStyle(EditorStyles.boldLabel);
            gray.normal.textColor = FixedColor;
            GUILayout.Label("━ 先行研究（s = s_ref）", gray);
            EditorGUILayout.EndHorizontal();
        }

        // =================================================================
        // ② s-ω グラフ
        // =================================================================

        private void DrawSlopeGraph(ComparisonSettings settings)
        {
            EditorGUILayout.LabelField("② 傾き s と角速度 ω（黄の縦線は ω_std）", EditorStyles.boldLabel);
            Rect plot = BeginGraph(GraphHeight, out Rect rect);

            var lines = new List<(Color color, Vector2[] points)>
            {
                (FixedColor, new[] { new Vector2(0f, settings.ReferenceSlope), new Vector2(MaxGraphOmega, settings.ReferenceSlope) }),
            };
            for (int i = 0; i < ModelComparison.AllModels.Length; i++)
            {
                DynamicModel model = ModelComparison.AllModels[i];
                lines.Add((ModelColors[i], Enumerable.Range(0, 181)
                    .Select(n => n * MaxGraphOmega / 180f)
                    .Select(w => new Vector2(w, settings.Slope(model, w)))
                    .ToArray()));
            }
            DrawLines(rect, plot, lines, new Rect(0f, 0f, MaxGraphOmega, 1f), 30f, 0.2f, "ω [°/秒]");
            DrawVerticalLine(plot, settings.StandardOmega / MaxGraphOmega, new Color(1f, 0.8f, 0.2f, 0.7f));
        }

        // =================================================================
        // ③ ある角速度のときの (v − r)-r グラフ
        // =================================================================

        private void DrawOffsetGraph(ComparisonSettings settings)
        {
            EditorGUILayout.LabelField("③ 頭の向き r ごとの画面のズレ v − r（角速度を選ぶ）", EditorStyles.boldLabel);
            _omega = EditorGUILayout.Slider("角速度 ω [°/秒]", _omega, 0f, MaxGraphOmega);
            Rect plot = BeginGraph(GraphHeight, out Rect rect);

            float sign = settings.Phi >= 0f ? 1f : -1f;
            Vector2[] Offsets(float s) => Enumerable.Range(0, 181)
                .Select(n => n * 0.5f)
                .Select(r => new Vector2(r, sign * (settings.View(sign * r, s) - sign * r)))
                .ToArray();

            var lines = new List<(Color, Vector2[])> { (FixedColor, Offsets(settings.ReferenceSlope)) };
            for (int i = 0; i < ModelComparison.AllModels.Length; i++)
            {
                lines.Add((ModelColors[i], Offsets(settings.Slope(ModelComparison.AllModels[i], _omega))));
            }
            DrawLines(rect, plot, lines, SymmetricRange(lines, 90f), 15f, 5f, "|r| [°]（見どころ側）");
            DrawVerticalLine(plot, Mathf.Abs(settings.Phi) / 90f, new Color(1f, 0.8f, 0.2f, 0.7f));
        }

        // =================================================================
        // ④ 同じ頭の動きのシミュレーション
        // =================================================================

        private void DrawSimulation(ComparisonSettings settings)
        {
            CameraCheckDriver.MotionPattern[] patterns = CameraCheckDriver.CreatePatterns(settings.Phi);
            EditorGUILayout.LabelField("④ 同じ頭の動きを与えたときの変化（シミュレーション、90Hz）", EditorStyles.boldLabel);
            _patternIndex = EditorGUILayout.Popup("頭の動き", Mathf.Clamp(_patternIndex, 0, patterns.Length - 1),
                patterns.Select(p => p.Name).ToArray());

            List<SimulationFrame> frames = Simulate(settings, patterns[_patternIndex]);
            float duration = frames[frames.Count - 1].Time;

            // 画面のズレ v − r
            EditorGUILayout.LabelField("画面のズレ v − r [°]", EditorStyles.miniLabel);
            Rect plot = BeginGraph(GraphHeight, out Rect rect);
            var lines = new List<(Color, Vector2[])>
            {
                (FixedColor, frames.Select(f => new Vector2(f.Time, f.FixedV - f.R)).ToArray()),
            };
            for (int i = 0; i < ModelComparison.AllModels.Length; i++)
            {
                int index = i; // ラムダ式の中で使うので、コピーしておく
                lines.Add((ModelColors[i], frames.Select(f => new Vector2(f.Time, f.V[index] - f.R)).ToArray()));
            }
            DrawLines(rect, plot, lines, SymmetricRange(lines, duration), 1f, 5f, "時間 [秒]");

            // 傾き s
            EditorGUILayout.LabelField("傾き s", EditorStyles.miniLabel);
            plot = BeginGraph(140f, out rect);
            var slopes = new List<(Color, Vector2[])>();
            for (int i = 0; i < ModelComparison.AllModels.Length; i++)
            {
                int index = i;
                slopes.Add((ModelColors[i], frames.Select(f => new Vector2(f.Time, f.S[index])).ToArray()));
            }
            DrawLines(rect, plot, slopes, new Rect(0f, 0f, duration, 1f), 1f, 0.25f, "時間 [秒]");

            // 頭の向き r
            EditorGUILayout.LabelField("頭の向き r [°]", EditorStyles.miniLabel);
            plot = BeginGraph(110f, out rect);
            var head = new List<(Color, Vector2[])> { (Color.gray, frames.Select(f => new Vector2(f.Time, f.R)).ToArray()) };
            DrawLines(rect, plot, head, SymmetricRange(head, duration), 1f, 45f, "時間 [秒]");

            if (GUILayout.Button("比較のデータを CSV に出力", GUILayout.Height(28))) Export(settings, patterns[_patternIndex].Name, frames);
        }

        private List<SimulationFrame> Simulate(ComparisonSettings settings, CameraCheckDriver.MotionPattern pattern)
        {
            List<HeadMove> moves = pattern.Steps
                .Select(s => new HeadMove(s.TargetYaw, s.Speed, s.HoldSeconds)).ToList();
            return ModelComparison.Simulate(settings, moves, _config.velocityFrameCount);
        }

        // =================================================================
        // CSV に出力
        // =================================================================

        private void Export(ComparisonSettings settings, string patternName, List<SimulationFrame> frames)
        {
            CultureInfo invariant = CultureInfo.InvariantCulture;
            string folder = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "ExperimentData");
            Directory.CreateDirectory(folder);
            string tag = string.Format(invariant, "k{0:0.###}_phi{1:0.#}_{2}", settings.Influence, settings.Phi,
                settings.WidthReference == WidthReference.Real ? "rfixed" : "vfixed");

            // ① s-ω の表
            var slopes = new StringBuilder("omega_deg_per_s,s_linear,s_hyperbolic,s_quadratic\n");
            for (int omega = 0; omega <= (int)MaxGraphOmega; omega++)
            {
                slopes.Append(omega.ToString(invariant));
                foreach (DynamicModel model in ModelComparison.AllModels)
                {
                    slopes.Append(',').Append(settings.Slope(model, omega).ToString("F4", invariant));
                }
                slopes.Append('\n');
            }
            File.WriteAllText(Path.Combine(folder, $"model_comparison_slope_{tag}.csv"), slopes.ToString(), new UTF8Encoding(true));

            // ② 数値の比較
            var metrics = new StringBuilder(
                "dynamic_model,s_at_0,s_at_2omega_std,saturation_omega,still_jitter_deg,standard_jitter_deg,stop_drift_deg\n");
            foreach (DynamicModel model in ModelComparison.AllModels)
            {
                ModelMetrics m = ModelComparison.Measure(settings, model);
                metrics.Append(string.Format(invariant, "{0},{1:F4},{2:F4},{3},{4:F3},{5:F3},{6:F3}\n",
                    m.Model, m.SlopeAtZero, m.SlopeAtDouble,
                    float.IsNaN(m.SaturationOmega) ? "" : m.SaturationOmega.ToString("F1", invariant),
                    m.StillJitter, m.StandardJitter, m.StopDrift));
            }
            File.WriteAllText(Path.Combine(folder, $"model_comparison_metrics_{tag}.csv"), metrics.ToString(), new UTF8Encoding(true));

            // ③ シミュレーションの時間変化
            var timeline = new StringBuilder(
                "time_s,r_deg,omega_deg_per_s,v_fixed,s_linear,s_hyperbolic,s_quadratic,v_linear,v_hyperbolic,v_quadratic\n");
            foreach (SimulationFrame f in frames)
            {
                timeline.Append(string.Format(invariant, "{0:F4},{1:F3},{2:F3},{3:F3}", f.Time, f.R, f.Omega, f.FixedV));
                foreach (float s in f.S) timeline.Append(',').Append(s.ToString("F4", invariant));
                foreach (float v in f.V) timeline.Append(',').Append(v.ToString("F3", invariant));
                timeline.Append('\n');
            }
            string timelinePath = Path.Combine(folder, $"model_comparison_timeline_{tag}_pattern{_patternIndex + 1}.csv");
            File.WriteAllText(timelinePath, timeline.ToString(), new UTF8Encoding(true));

            Debug.Log($"[ModelComparisonWindow] 「{patternName}」の比較データを出力しました：{folder}");
            EditorUtility.RevealInFinder(timelinePath);
        }

        // =================================================================
        // グラフを描くための小さな関数
        // =================================================================

        /// <summary>グラフの場所を確保して背景を塗り、線を描く範囲を返します。</summary>
        private static Rect BeginGraph(float height, out Rect rect)
        {
            rect = GUILayoutUtility.GetRect(100f, 10000f, height, height, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(rect, BackgroundColor);
            return new Rect(rect.x + 40f, rect.y + 8f, rect.width - 52f, rect.height - 30f);
        }

        /// <summary>横は 0〜xMax、縦はデータが収まる上下対称の範囲を返します。</summary>
        private static Rect SymmetricRange(List<(Color color, Vector2[] points)> lines, float xMax)
        {
            float max = lines.SelectMany(l => l.points).Select(p => Mathf.Abs(p.y)).DefaultIfEmpty(1f).Max();
            max = Mathf.Max(1f, Mathf.Ceil(max / 5f) * 5f);
            return new Rect(0f, -max, xMax, max * 2f);
        }

        /// <summary>目盛りと折れ線を描きます。range は x と y の範囲です。</summary>
        private static void DrawLines(Rect rect, Rect plot, List<(Color color, Vector2[] points)> lines, Rect range,
            float xStep, float yStep, string xLabel)
        {
            // 描画は「Repaint」のイベントのときだけ行う
            if (Event.current.type != EventType.Repaint) return;

            var label = new GUIStyle(EditorStyles.miniLabel);
            label.normal.textColor = Color.white;

            Vector3 ToScreen(Vector2 p) => new Vector3(
                Mathf.Lerp(plot.x, plot.xMax, (p.x - range.xMin) / range.width),
                Mathf.Lerp(plot.yMax, plot.y, (p.y - range.yMin) / range.height));

            // 縦軸の目盛り（細かくなりすぎないように間隔を広げる）
            while (range.height / yStep > 8f) yStep *= 2f;
            for (float y = Mathf.Ceil(range.yMin / yStep) * yStep; y <= range.yMax + 1e-4f; y += yStep)
            {
                float screenY = ToScreen(new Vector2(range.xMin, y)).y;
                Handles.color = new Color(1f, 1f, 1f, Mathf.Abs(y) < 1e-4f ? 0.35f : 0.12f);
                Handles.DrawAAPolyLine(1f, new Vector3(plot.x, screenY), new Vector3(plot.xMax, screenY));
                GUI.Label(new Rect(rect.x + 4f, screenY - 8f, 36f, 16f), y.ToString("0.##"), label);
            }

            // 横軸の目盛り
            while (range.width / xStep > 12f) xStep *= 2f;
            for (float x = range.xMin; x <= range.xMax + 1e-4f; x += xStep)
            {
                float screenX = ToScreen(new Vector2(x, range.yMin)).x;
                Handles.color = new Color(1f, 1f, 1f, 0.1f);
                Handles.DrawAAPolyLine(1f, new Vector3(screenX, plot.y), new Vector3(screenX, plot.yMax));
                GUI.Label(new Rect(screenX - 10f, plot.yMax + 2f, 40f, 16f), x.ToString("0.##"), label);
            }
            GUI.Label(new Rect(plot.xMax - 130f, plot.y, 130f, 16f), "横軸：" + xLabel, label);

            // 折れ線
            foreach ((Color color, Vector2[] points) in lines)
            {
                Handles.color = color;
                Handles.DrawAAPolyLine(2.5f, points.Select(ToScreen).ToArray());
            }
        }

        /// <summary>グラフに縦の線を引きます。t は左端 0〜右端 1 の位置です。</summary>
        private static void DrawVerticalLine(Rect plot, float t, Color color)
        {
            if (Event.current.type != EventType.Repaint) return;
            float x = Mathf.Lerp(plot.x, plot.xMax, Mathf.Clamp01(t));
            Handles.color = color;
            Handles.DrawDottedLine(new Vector3(x, plot.y), new Vector3(x, plot.yMax), 4f);
        }
    }
}
