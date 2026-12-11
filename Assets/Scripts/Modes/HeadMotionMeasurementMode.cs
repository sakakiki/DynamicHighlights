// =====================================================================
// HeadMotionMeasurementMode.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   「頭の動きの計測モード」です。次の2つを、同じ操作で測ります。
//     ・標準角速度 ω_std を決めるための、|ω| の平均
//     ・反転の機械的サンプリングで試す角加速度 α を決めるための、加速と減速のピーク
//       （2026-12-11 の教授の指摘「α は実測して決める。適当に決めない」）
//   以前の「標準角速度測定モード」に α の計測を足して、1つにまとめたものです。
//
// 【できること】
//   ・VR の視界の正面と実験者パネルに、いまの角速度 |ω| と角加速度 α を出し続ける
//       |ω| … 本研究の計算（直近 N フレームの単純平均）
//       α  … N フレーム離れた ω̄ の差を時間で割ったもの（Core/HeadMotionMeasurement.cs）
//              速さが増えていれば「加速」、減っていれば「減速」と表示する
//   ・コントローラーのトリガーを引いている間を1回の計測として、
//       |ω| の平均（時間で重みを付ける）と、加速・減速それぞれのピーク（いちばん大きい |α|）を測る
//       引いている間 … 経過時間・途中の平均・途中のピークを表示
//       離したら     … 結果を残して表示し、その間のフレームログを保存する
//   ・過去の計測結果の一覧を表示する（一覧は Play を止めると消えるが、フレームログは残る）
//
// 【保存するファイル】（1回の計測 = 1ファイル）
//   ExperimentData/HeadMotion/被験者ID_HeadMotion_日時_frames.csv
//   列：frame, trial_time_s, r_deg, omega_deg_per_s, alpha_deg_per_s2（α がまだ求まらないときは空欄）
//   メニュー「反転の機械的サンプリング」は、このフォルダの全ファイルのピークの最小・中央値・最大を α に使います。
//
// 【他のファイルとの関係】
//   GazeDirectionController（r と ω を読む）、ControllerInput（トリガー）、
//   視界に固定した表示（InstructionPanel をカメラの子に置いたもの）、
//   Core/TimeWeightedAverage.cs（平均）、Core/HeadMotionMeasurement.cs（α とピーク）を使います。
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
    /// 頭の動き（標準角速度と角加速度のピーク）を計測するモードです。
    /// </summary>
    public class HeadMotionMeasurementMode : ExperimentModeBase
    {
        /// <summary>1回分の計測結果</summary>
        public struct Result
        {
            public float Average;      // 平均の |ω| [度/秒]
            public float Duration;     // 測った時間 [秒]
            public float Acceleration; // 加速のピーク [度/秒²]（無ければ 0）
            public float Deceleration; // 減速のピーク [度/秒²]（無ければ 0）
        }

        /// <summary>フレームログを置くフォルダの名前（ExperimentData の中）</summary>
        public const string FolderName = "HeadMotion";

        public override string ModeName => "頭の動きの計測（ω_std・α）";

        /// <summary>過去の計測結果</summary>
        public IReadOnlyList<Result> Results => _results;

        /// <summary>フレームログのフォルダ</summary>
        public string OutputFolder => Path.Combine(flow.logger.OutputDirectory, FolderName);

        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        private readonly List<Result> _results = new List<Result>(); // 過去の計測結果（実行中だけ保持）
        private readonly TimeWeightedAverage _current = new TimeWeightedAverage();
        private readonly AlphaPeaks _peaks = new AlphaPeaks();
        private AngularAccelerationEstimator _acceleration;
        private bool _measuring;
        private StreamWriter _writer;      // 計測中のフレームログ
        private int _frame;
        private MeasuredHeadMotion _folderSummary; // 保存した記録すべての集計（ボタンを押したときに作る）
        private bool _summaryRequested;            // 集計のボタンを押したか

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
            _measuring = false;
            _current.Reset();
            _peaks.Reset();
            _acceleration = new AngularAccelerationEstimator(flow.config != null ? flow.config.velocityFrameCount : 5);
            flow.controller.Recenter();
        }

        public override void End()
        {
            FinishMeasurement();
            base.End();
        }

        private void OnDisable()
        {
            // Play を止めたときも、書きかけのファイルを閉じる
            CloseLog();
        }

        // GazeDirectionController（実行順 -100）の LateUpdate の後に呼ばれるので、このフレームの r と ω を読める
        private void LateUpdate()
        {
            if (!IsActive) return;

            float omega = flow.controller.Omega;
            _acceleration.AddSample(Time.timeAsDouble, omega); // α は計測していないときも求め続ける（いまの値を出すため）
            bool held = flow.controllerInput.TriggerHeld;

            if (held && !_measuring) StartMeasurement(); // 引き始め：新しい計測を始める

            if (held)
            {
                _current.Add(Mathf.Abs(omega), Time.deltaTime);
                if (_acceleration.HasValue) _peaks.Add(omega, _acceleration.Alpha, HeadMotionMeasurement.DefaultMinOmega);
                WriteFrame(omega);
            }
            else if (_measuring)
            {
                FinishMeasurement(); // 離した：結果を残す
            }

            flow.headDisplay.Show(BuildDisplayText(omega));
        }

        // =================================================================
        // 計測の開始と終了
        // =================================================================

        private void StartMeasurement()
        {
            _measuring = true;
            _current.Reset();
            _peaks.Reset();
            _frame = 0;

            Directory.CreateDirectory(OutputFolder);
            string fileName = $"{flow.participantId}_HeadMotion_{DateTime.Now:yyyyMMdd_HHmmss}_frames.csv";
            // UTF-8（BOM付き）：Excel で開いても日本語が文字化けしない（ExperimentLogger と同じ）
            _writer = new StreamWriter(Path.Combine(OutputFolder, fileName), false, new UTF8Encoding(true));
            _writer.WriteLine("frame,trial_time_s,r_deg,omega_deg_per_s,alpha_deg_per_s2");
        }

        private void FinishMeasurement()
        {
            if (!_measuring) return;
            _measuring = false;
            CloseLog();
            if (_current.Duration > 0f)
            {
                _results.Add(new Result
                {
                    Average = _current.Average,
                    Duration = _current.Duration,
                    Acceleration = _peaks.Acceleration,
                    Deceleration = _peaks.Deceleration,
                });
            }
        }

        private void WriteFrame(float omega)
        {
            if (_writer == null) return;
            string alpha = _acceleration.HasValue ? _acceleration.Alpha.ToString("F1", Invariant) : "";
            _writer.WriteLine(string.Format(Invariant, "{0},{1:F4},{2:F3},{3:F3},{4}",
                _frame, _current.Duration, flow.controller.RealYaw, omega, alpha));
            _frame++;
        }

        private void CloseLog()
        {
            if (_writer == null) return;
            _writer.Close();
            _writer = null;
        }

        // =================================================================
        // 表示
        // =================================================================

        /// <summary>いまの α を「+350 °/秒²（加速）」のような文字にします（ほぼ止まっているときは —）。</summary>
        private string DescribeCurrentAlpha(float omega)
        {
            if (_acceleration == null || !_acceleration.HasValue) return "—";
            int kind = AngularAccelerationEstimator.Classify(omega, _acceleration.Alpha, HeadMotionMeasurement.DefaultMinOmega);
            if (kind == 0) return "—（ほぼ止まっている）";
            return $"{Mathf.Abs(_acceleration.Alpha):F0} °/秒²（{(kind > 0 ? "加速" : "減速")}）";
        }

        private static string Peak(float value) => value > 0f ? $"{value:F0}" : "—";

        /// <summary>VR の視界に出す文章を作ります。</summary>
        private string BuildDisplayText(float omega)
        {
            string status;
            if (_measuring)
            {
                status = $"計測中　{_current.Duration:F1} 秒\n平均 |ω|　{_current.Average:F1} °/秒\n" +
                         $"ピーク　加速 {Peak(_peaks.Acceleration)}・減速 {Peak(_peaks.Deceleration)} °/秒²";
            }
            else if (_results.Count > 0)
            {
                Result last = _results[_results.Count - 1];
                status = $"直近の結果（{last.Duration:F1} 秒）\n平均 |ω| {last.Average:F1} °/秒\n" +
                         $"ピーク　加速 {Peak(last.Acceleration)}・減速 {Peak(last.Deceleration)} °/秒²\n" +
                         "もう一度測るにはトリガーを引いてください";
            }
            else
            {
                status = "トリガーを引いている間を計測します";
            }

            return $"【頭の動きの計測】\n\nいまの角速度　{Mathf.Abs(omega):F0} °/秒\nいまの角加速度　{DescribeCurrentAlpha(omega)}\n\n{status}";
        }

        public override void DrawPanel()
        {
            var small = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true };
            float omega = flow.controller.Omega;
            GUILayout.Label("頭の動きの計測モード（標準角速度 ω_std と角加速度 α）");
            GUILayout.Label($"いまの |ω| = {Mathf.Abs(omega):F1} °/秒　いまの α = {DescribeCurrentAlpha(omega)}");
            if (_measuring)
            {
                GUILayout.Label($"計測中 {_current.Duration:F1} 秒　平均 |ω| {_current.Average:F1}　" +
                                $"ピーク 加速 {Peak(_peaks.Acceleration)}・減速 {Peak(_peaks.Deceleration)} °/秒²");
            }
            GUILayout.Label("トリガー（キーボードは T）を引いている間を1回の計測として、|ω| の平均と、加速・減速のピークを測ります。", small);

            if (_results.Count == 0)
            {
                GUILayout.Label("まだ結果はありません。");
            }
            else
            {
                int from = Mathf.Max(0, _results.Count - 10);
                for (int i = from; i < _results.Count; i++)
                {
                    Result r = _results[i];
                    GUILayout.Label($"　{i + 1}回目（{r.Duration:F1} 秒）：平均 |ω| {r.Average:F1} °/秒　" +
                                    $"ピーク 加速 {Peak(r.Acceleration)}・減速 {Peak(r.Deceleration)} °/秒²", small);
                }
                GUILayout.Label($"全 {_results.Count} 回の平均 |ω| の平均：{_results.Average(r => r.Average):F1} °/秒" +
                                $"（設定の標準角速度 {flow.config.OmegaStd:F1}）", small);
                if (GUILayout.Button("一覧を消す（保存したファイルは残る）")) _results.Clear();
            }

            // 保存した記録すべて（このフォルダの全ファイル）のピークの集計。サンプリングで使う値と同じ
            GUILayout.Space(6);
            if (GUILayout.Button("保存した記録すべてのピークを集計", GUILayout.Height(26)))
            {
                string[] files = Directory.Exists(OutputFolder) ? Directory.GetFiles(OutputFolder, "*_frames.csv") : new string[0];
                _folderSummary = HeadMotionMeasurement.Measure(files);
                _summaryRequested = true;
            }
            if (_summaryRequested && _folderSummary == null)
            {
                GUILayout.Label("加速と減速のピークがある記録が、まだありません。", small);
            }
            else if (_folderSummary != null)
            {
                string Join(float[] values) => string.Join("・", values.Select(v => v.ToString("F0", Invariant)));
                string labels = string.Join("・", _folderSummary.Labels);
                GUILayout.Label($"全 {_folderSummary.Files} 回の計測のピークの{labels}：" +
                                $"加速 {Join(_folderSummary.AccelerationAlphas)}、減速 {Join(_folderSummary.DecelerationAlphas)} °/秒²", small);
                GUILayout.Label("メニュー「反転の機械的サンプリング」は、この値を α に使います。", small);
            }
            GUILayout.Label($"保存先：{OutputFolder}", new GUIStyle(small) { fontSize = 12 });
        }
    }
}
