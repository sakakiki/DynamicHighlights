// =====================================================================
// AlphaMeasurementMode.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   「角加速度（α）計測モード」です。HMD をかぶった人の頭の向き r を記録し、
//   反転の機械的サンプリングで試す角加速度 α を実測で決めるためのフレームログを作ります
//   （2026-12-11 の教授の指摘「α は実測して決める。適当に決めない」）。
//
// 【課題は2種類（実験者パネルで選ぶ）】
//   ① 目標を順に見る（初期値）
//        見どころ（黄色い筒）を、いろいろな方向（初期値 −90〜90°）に順に出します。
//        被験者は、出た目標に「ふだん見るように」顔を向けます（速さの指示はしない）。
//        目標とのずれが「注視とみなす角度」（ExperimentConfig の Gaze Angle Threshold）以内の状態が
//        0.5 秒続いたら、次の方向に移します。本番の「見どころに顔を向けて止まる」動きに近い、
//        止まった状態からの加速と、止まるまでの減速が記録できます。
//        決めた数（初期値 20 回）を見終わると、自動で記録を終えます。
//   ② 自由に見回す
//        目標は出しません。景色を自由に見回してもらいます。トリガーでもう一度押すまで記録します。
//
// 【操作】
//   コントローラーのトリガー（キーボードは T）か、実験者パネルのボタンで記録を始めます。
//   記録中にもう一度押すと、途中で終えます。始める前に被験者に正面を向いてもらい、R キーでリセンターします。
//   記録中の視界は「制御なし」（v = r）です。
//
// 【保存するファイル】
//   ExperimentData/AlphaMeasurement/被験者ID_Alpha_課題_日時_frames.csv
//   列：frame, trial_time_s, r_deg, omega_deg_per_s, target_yaw_deg（目標が無いときは空欄）
//   メニュー「反転の機械的サンプリング」は、このフォルダのログから α を求めます（Core/HeadMotionMeasurement.cs）。
//
// 【他のファイルとの関係】
//   Core/AlphaMeasurementTask.cs（目標の順番と「見た」の判定）、Core/HeadMotionMeasurement.cs（α の計算）、
//   GazeDirectionController（r と ω を読む）、ControllerInput（トリガー）、TargetObject（目標の表示）を使います。
//   HMD が無いときは、←→（Shift で速く）で頭を回し、T キーをトリガーの代わりにできます。
// =====================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DynamicHighlights.Core;
using UnityEngine;

namespace DynamicHighlights
{
    /// <summary>
    /// 頭の角加速度 α を実測するためのモードです。
    /// </summary>
    public class AlphaMeasurementMode : ExperimentModeBase
    {
        /// <summary>課題の種類</summary>
        public enum Task
        {
            /// <summary>目標を順に見る</summary>
            Guided,
            /// <summary>自由に見回す</summary>
            Free,
        }

        [Header("■ 目標を順に見る課題")]
        [Tooltip("目標を出す方向の候補 [度]（正面 0°、右がプラス）")]
        public float[] targetYaws = { -90f, -60f, -45f, -30f, -15f, 0f, 15f, 30f, 45f, 60f, 90f };

        [Tooltip("1回の記録で見る目標の数")]
        public int targetsPerRun = 20;

        [Tooltip("ひとつ前の目標から、少なくともこれだけ離れた方向に出す [度]")]
        public float minimumStep = 30f;

        [Tooltip("目標を見続けたら「見た」とする時間 [秒]")]
        public float holdSeconds = 0.5f;

        [Tooltip("記録を始めてから最初の目標を出すまでの時間 [秒]（止まっている状態も記録するため）")]
        public float firstTargetDelay = 1.0f;

        [Tooltip("目標を見てから、次の目標を出すまでの時間 [秒]")]
        public float nextTargetDelay = 0.3f;

        /// <summary>1回の記録の結果（画面表示用）</summary>
        public struct RunResult
        {
            public Task Task;
            public float Duration;           // 記録した時間 [秒]
            public int Targets;              // 見た目標の数（自由に見回す課題では 0）
            public MeasuredHeadMotion Alpha; // この記録だけから求めた α（足りなければ null）
            public string FileName;
        }

        public override string ModeName => "角加速度（α）計測";

        /// <summary>記録したフレームログを置くフォルダの名前（ExperimentData の中）</summary>
        public const string FolderName = "AlphaMeasurement";

        /// <summary>いま記録しているか</summary>
        public bool IsRecording => _writer != null;

        /// <summary>いま選んでいる課題</summary>
        public Task CurrentTask { get; set; } = Task.Guided;

        /// <summary>記録したフレームログのフォルダ</summary>
        public string OutputFolder => Path.Combine(flow.logger.OutputDirectory, FolderName);

        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        private readonly List<RunResult> _results = new List<RunResult>();
        private readonly List<double> _times = new List<double>(); // この記録の時刻（あとで α を求める）
        private readonly List<float> _yaws = new List<float>();    // この記録の r
        private readonly GazeHold _hold = new GazeHold();
        private StreamWriter _writer;
        private string _fileName = "";
        private float _time;               // 記録を始めてからの時間 [秒]
        private int _frame;                // 記録を始めてからのフレーム数
        private List<float> _sequence = new List<float>(); // 目標の方向の順番
        private int _targetIndex;          // いま何番目の目標か
        private float? _targetYaw;         // いま出している目標の方向（出していなければ null）
        private float _waitUntil;          // 次の目標を出す時刻 [秒]
        private int _seed;                 // 目標の順番を作る乱数の種（記録のたびに変える）
        private MeasuredHeadMotion _folderSummary; // フォルダ全体の集計（ボタンを押したときに作る）

        public override string NotReadyReason
        {
            get
            {
                string reason = base.NotReadyReason;
                if (reason != "") return reason;
                return flow.logger == null ? "ExperimentLogger が見つかりません。" : "";
            }
        }

        public override void Begin()
        {
            base.Begin();
            _seed = Environment.TickCount;
            flow.controller.Recenter();
        }

        public override void End()
        {
            StopRecording();
            base.End();
        }

        private void OnDisable()
        {
            // Play を止めたときも、書きかけのファイルを閉じる
            StopRecording();
        }

        // GazeDirectionController（実行順 -100）の LateUpdate の後に呼ばれるので、このフレームの r と ω を読める
        private void LateUpdate()
        {
            if (!IsActive) return;

            if (flow.controllerInput.TriggerPressedThisFrame)
            {
                if (IsRecording) StopRecording();
                else StartRecording();
            }

            if (IsRecording)
            {
                _time += Time.deltaTime;
                _frame++;
                WriteFrame(); // 先に書く（全部見終わると StepGuided の中で記録を終えるため）
                if (CurrentTask == Task.Guided) StepGuided();
            }

            flow.headDisplay.Show(BuildDisplayText());
        }

        // =================================================================
        // 記録の開始と終了
        // =================================================================

        /// <summary>記録を始めます。</summary>
        public void StartRecording()
        {
            if (IsRecording) return;
            Directory.CreateDirectory(OutputFolder);
            string taskCode = CurrentTask == Task.Guided ? "Guided" : "Free";
            _fileName = $"{flow.participantId}_Alpha_{taskCode}_{DateTime.Now:yyyyMMdd_HHmmss}_frames.csv";
            // UTF-8（BOM付き）：Excel で開いても日本語が文字化けしない（ExperimentLogger と同じ）
            _writer = new StreamWriter(Path.Combine(OutputFolder, _fileName), false, new UTF8Encoding(true));
            _writer.WriteLine("frame,trial_time_s,r_deg,omega_deg_per_s,target_yaw_deg");

            _time = 0f;
            _frame = 0;
            _times.Clear();
            _yaws.Clear();
            _hold.Reset();
            _targetIndex = 0;
            _targetYaw = null;
            _waitUntil = firstTargetDelay;
            _sequence = AlphaMeasurementTask.MakeTargetSequence(Mathf.Max(1, targetsPerRun), targetYaws, minimumStep, _seed++);
            WriteFrame(); // 始めた瞬間の向きも記録する
        }

        /// <summary>記録を終えて、ファイルを閉じ、この記録の α を求めます。</summary>
        public void StopRecording()
        {
            if (_writer == null) return;
            _writer.Close();
            _writer = null;
            HideTarget();

            var accelerations = new List<float>();
            var decelerations = new List<float>();
            int frameCount = flow.config != null ? Mathf.Max(1, flow.config.velocityFrameCount) : 5;
            HeadMotionMeasurement.CollectAlphas(_times, _yaws, frameCount, HeadMotionMeasurement.DefaultMinOmega, accelerations, decelerations);
            _results.Add(new RunResult
            {
                Task = CurrentTask,
                Duration = _time,
                Targets = CurrentTask == Task.Guided ? _targetIndex : 0,
                Alpha = HeadMotionMeasurement.Summarize(accelerations, decelerations, 1,
                    HeadMotionMeasurement.DefaultPercentiles, HeadMotionMeasurement.DefaultMinOmega),
                FileName = _fileName,
            });
            Debug.Log($"[AlphaMeasurement] 記録を保存しました：{Path.Combine(OutputFolder, _fileName)}");
        }

        /// <summary>1フレーム分をファイルに書きます。</summary>
        private void WriteFrame()
        {
            float r = flow.controller.RealYaw;
            _times.Add(_time);
            _yaws.Add(r);
            string target = _targetYaw.HasValue ? _targetYaw.Value.ToString("F1", Invariant) : "";
            _writer.WriteLine(string.Format(Invariant, "{0},{1:F4},{2:F3},{3:F3},{4}",
                _frame, _time, r, flow.controller.Omega, target));
        }

        // =================================================================
        // 目標を順に見る課題
        // =================================================================

        private void StepGuided()
        {
            if (_targetYaw.HasValue)
            {
                // 目標とのずれ（-180〜180° に直してから比べる）
                float error = Mathf.DeltaAngle(flow.controller.RealYaw, _targetYaw.Value);
                if (_hold.Update(error, Time.deltaTime, flow.config.gazeAngleThreshold, holdSeconds))
                {
                    // 見た：目標を消し、少し待ってから次を出す
                    HideTarget();
                    _targetIndex++;
                    _waitUntil = _time + nextTargetDelay;
                    if (_targetIndex >= _sequence.Count) StopRecording(); // 全部見終わった
                }
            }
            else if (_time >= _waitUntil && _targetIndex < _sequence.Count)
            {
                ShowTarget(_sequence[_targetIndex]);
            }
        }

        /// <summary>目標に使うオブジェクト（見どころの黄色い筒。無ければ最初のオブジェクト）</summary>
        private TargetObject TargetMarker =>
            flow.targets.FirstOrDefault(t => t != null && t.targetId == ExperimentPlan.HighlightTargetId)
            ?? flow.targets.FirstOrDefault(t => t != null);

        private void ShowTarget(float yaw)
        {
            _targetYaw = yaw;
            _hold.Reset();
            TargetObject marker = TargetMarker;
            if (marker == null) return;
            marker.PlaceAtYaw(yaw);
            marker.SetVisible(true);
        }

        private void HideTarget()
        {
            _targetYaw = null;
            TargetObject marker = TargetMarker;
            if (marker != null) marker.SetVisible(false);
        }

        // =================================================================
        // 表示
        // =================================================================

        /// <summary>VR の視界に出す文章を作ります。</summary>
        private string BuildDisplayText()
        {
            if (!IsRecording)
            {
                string howTo = CurrentTask == Task.Guided
                    ? "黄色い筒が出たら、ふだん見るように顔を向けてください。\n見たら次の場所に移ります。"
                    : "景色を自由に見回してください。";
                return "【頭の動きの計測】\n\n" + howTo + "\n\n正面を向いて、トリガーを引くと始まります";
            }
            if (CurrentTask == Task.Guided)
            {
                return _targetYaw.HasValue
                    ? $"黄色い筒を見てください\n\n{_targetIndex + 1} / {_sequence.Count}"
                    : $"\n\n{Mathf.Min(_targetIndex + 1, _sequence.Count)} / {_sequence.Count}";
            }
            return $"自由に見回してください\n\n{_time:F0} 秒\n終えるときはトリガーを引いてください";
        }

        public override void DrawPanel()
        {
            var small = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true };
            GUILayout.Label("角加速度（α）計測モード");
            GUILayout.Label("反転の機械的サンプリングで使う α を、頭の動きの記録から求めます。視界は制御なし（v = r）です。", small);

            // 課題の選択（記録中は変えられない）
            GUI.enabled = !IsRecording;
            GUILayout.BeginHorizontal();
            if (GUILayout.Toggle(CurrentTask == Task.Guided, "目標を順に見る", GUI.skin.button)) CurrentTask = Task.Guided;
            if (GUILayout.Toggle(CurrentTask == Task.Free, "自由に見回す", GUI.skin.button)) CurrentTask = Task.Free;
            GUILayout.EndHorizontal();
            GUI.enabled = true;

            if (IsRecording)
            {
                string progress = CurrentTask == Task.Guided ? $"　目標 {_targetIndex}/{_sequence.Count}" : "";
                GUILayout.Label($"記録中　{_time:F1} 秒{progress}　いまの r = {flow.controller.RealYaw:F1}°");
                if (GUILayout.Button("記録を終える（トリガー / T でも可）", GUILayout.Height(30))) StopRecording();
            }
            else
            {
                GUILayout.Label("被験者に正面を向いてもらい、R でリセンターしてから始めます。", small);
                if (GUILayout.Button("記録を始める（トリガー / T でも可）", GUILayout.Height(30))) StartRecording();
            }

            // この実行中の記録の一覧
            GUILayout.Space(6);
            if (_results.Count == 0)
            {
                GUILayout.Label("まだ記録はありません。", small);
            }
            else
            {
                int from = Mathf.Max(0, _results.Count - 8);
                for (int i = from; i < _results.Count; i++)
                {
                    RunResult result = _results[i];
                    string task = result.Task == Task.Guided ? $"目標 {result.Targets} 回" : "自由";
                    GUILayout.Label($"{i + 1}回目（{task}・{result.Duration:F0} 秒）：{DescribeAlpha(result.Alpha)}", small);
                }
            }

            // フォルダ全体（これまでの記録すべて）の集計。サンプリングで使う値と同じ
            GUILayout.Space(6);
            if (GUILayout.Button("保存した記録すべてを集計", GUILayout.Height(26)))
            {
                string[] files = Directory.Exists(OutputFolder) ? Directory.GetFiles(OutputFolder, "*_frames.csv") : new string[0];
                int frameCount = Mathf.Max(1, flow.config.velocityFrameCount);
                _folderSummary = HeadMotionMeasurement.Measure(files, frameCount);
            }
            if (_folderSummary != null)
            {
                GUILayout.Label($"全 {_folderSummary.Files} ファイル：{DescribeAlpha(_folderSummary)}", small);
                GUILayout.Label("メニュー「反転の機械的サンプリング」は、この値（50・90・99 パーセント）を α に使います。", small);
            }
            GUILayout.Label($"保存先：{OutputFolder}", new GUIStyle(small) { fontSize = 12 });
        }

        /// <summary>α の集計を1行の文章にします。</summary>
        private static string DescribeAlpha(MeasuredHeadMotion m)
        {
            if (m == null) return "α を求めるのに足りるだけの動きがありません";
            string Join(float[] values) => string.Join("・", values.Select(v => v.ToString("F0", Invariant)));
            return $"加速 {Join(m.AccelerationAlphas)}、減速 {Join(m.DecelerationAlphas)} °/秒²" +
                   $"（{string.Join("・", m.Percentiles.Select(p => p.ToString("0", Invariant)))} パーセント）";
        }
    }
}
