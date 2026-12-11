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
// 【α は2種類を並べて測る】（求め方は Core/HeadMotionMeasurement.cs）
//   ・α（制御が受ける α。主に使う値）…… ω̄ の1フレームごとの差 (ω̄ₙ − ω̄ₙ₋₁)/Δt
//       制御は5フレーム平均の ω̄ から s を決めるので、反転の式の α はこれです（5フレーム平均の α と同じ）。
//   ・α（なめらか。比べるための値）…… N フレーム離れた ω̄ の差 (ω̄ₙ − ω̄ₙ₋₅)/(5Δt)
//       上をさらに5フレーム平均したもの。HMD の小さな揺れは消えるが、短く鋭いピークは小さく出る。
//   2つの差が大きいときは、揺れや一瞬の飛びがピークに入っている疑いがあります。
//
// 【できること】
//   ・VR の視界の正面と実験者パネルに、いまの角速度 |ω| と角加速度 α を出し続ける
//       速さが増えていれば「加速」、減っていれば「減速」と表示する
//   ・コントローラーのトリガーを引いている間を1回の計測として、
//       |ω| の平均（時間で重みを付ける）と、加速・減速それぞれのピーク（いちばん大きい |α|）を測る
//       引いている間 … 経過時間・途中の平均・途中のピークを表示
//       離したら     … 結果を残して表示し、その間のフレームログを保存する
//   ・過去の計測結果の一覧を表示する（一覧は Play を止めると消えるが、フレームログは残る）
//
// 【保存するファイル】（1回の計測 = 1ファイル）
//   ExperimentData/HeadMotion/被験者ID_HeadMotion_日時_frames.csv
//   列：frame, trial_time_s, r_deg, omega_deg_per_s,
//       alpha_deg_per_s2（制御が受ける α）, alpha_smooth_deg_per_s2（なめらかにした α）
//       （α がまだ求まらないときは空欄）
//       ほかに、r の「飛び」の原因を調べるための列（Util/XRFrameStats.cs の説明を参照）：
//       realtime_s（現実の時刻）, delta_time_s（Unity のフレーム時間）, hmd_update_time_s（HMD の値が更新された時刻）,
//       refresh_hz, dropped_frames, present_count, app_gpu_time, compositor_gpu_time, motion_to_photon
//       （HMD のプラグインが対応していない値は空欄）
//       ω の時刻の修正（2026-12-11）を確かめるための列：
//       time_base（ω の時刻：display = 表示時刻、unity = Unity の時刻）, omega_time_s（ω を求めた時刻）,
//       omega_unity_time_deg_per_s・alpha_unity_time_deg_per_s2（修正前と同じ Unity の時刻で求めた ω と α。制御には使わない）
//       メニュー「DynamicHighlights → 頭の動きの計測ログを確認」で、修正が正しく効いているかを確かめられます。
//   メニュー「反転の機械的サンプリング」は、このフォルダの全ファイルの「制御が受ける α」のピークの
//   最小・中央値・最大を α に使います。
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
            public float Acceleration; // 加速のピーク（制御が受ける α）[度/秒²]（無ければ 0）
            public float Deceleration; // 減速のピーク（制御が受ける α）[度/秒²]（無ければ 0）
            public float SmoothAcceleration; // 加速のピーク（なめらかにした α）[度/秒²]
            public float SmoothDeceleration; // 減速のピーク（なめらかにした α）[度/秒²]
            public int LateFrames;           // 遅れたフレーム（画面の更新 1.5 回分より長くかかった）の数（更新の速さが分からなければ -1）
            public int DroppedFrames;        // HMD が報告した、落ちたフレームの合計（報告が無ければ -1）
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
        private readonly AlphaPeaks _peaks = new AlphaPeaks();       // 制御が受ける α のピーク
        private readonly AlphaPeaks _smoothPeaks = new AlphaPeaks(); // なめらかにした α のピーク
        private AngularAccelerationEstimator _alpha;       // 制御が受ける α（ω̄ の1フレームごとの差）
        private AngularAccelerationEstimator _smoothAlpha; // なめらかにした α（N フレーム離れた ω̄ の差）
        private AngularAccelerationEstimator _unityAlpha;  // 確認用：修正前と同じ Unity の時刻で求めた ω と時刻での α（制御が受ける α の修正前の値）
        private bool _measuring;
        private StreamWriter _writer;      // 計測中のフレームログ
        private int _frame;
        private MeasuredHeadMotion _folderSummary;       // 保存した記録すべての集計（制御が受ける α）
        private MeasuredHeadMotion _folderSmoothSummary; // 同じく、なめらかにした α
        private bool _summaryRequested;                  // 集計のボタンを押したか
        private int _lateFrames;          // この計測で遅れたフレームの数（-1 = 画面の更新の速さが分からない）
        private int _droppedFrames;       // この計測で HMD が報告した落ちたフレームの合計（-1 = 報告が無い）
        private XRFrameSample _xr;        // このフレームの XR の統計

        private int FrameCount => flow.config != null ? Mathf.Max(1, flow.config.velocityFrameCount) : 5;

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
            _smoothPeaks.Reset();
            _alpha = AngularAccelerationEstimator.Create(AlphaDefinition.PerFrame, FrameCount);
            _smoothAlpha = AngularAccelerationEstimator.Create(AlphaDefinition.Smoothed, FrameCount);
            _unityAlpha = AngularAccelerationEstimator.Create(AlphaDefinition.PerFrame, FrameCount);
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
            _xr = XRFrameStats.Read(); // 飛びの原因を調べるための統計（計測していないときも、いまの値を出すために読む）
            // α は計測していないときも求め続ける（いまの値を出すため）
            // α は ω と同じ時刻（HMD のときは表示時刻）で求める
            double omegaTime = flow.controller.OmegaTime;
            _alpha.AddSample(omegaTime, omega);
            _smoothAlpha.AddSample(omegaTime, omega);
            _unityAlpha.AddSample(Time.timeAsDouble, flow.controller.OmegaUnityTime); // 確認用（修正前の計算）
            bool held = flow.controllerInput.TriggerHeld;

            if (held && !_measuring) StartMeasurement(); // 引き始め：新しい計測を始める

            if (held)
            {
                _current.Add(Mathf.Abs(omega), Time.deltaTime);
                if (_alpha.HasValue) _peaks.Add(omega, _alpha.Alpha, HeadMotionMeasurement.DefaultMinOmega);
                if (_smoothAlpha.HasValue) _smoothPeaks.Add(omega, _smoothAlpha.Alpha, HeadMotionMeasurement.DefaultMinOmega);
                CountLateFrame();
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
            _smoothPeaks.Reset();
            _frame = 0;
            _lateFrames = 0;
            _droppedFrames = 0;

            Directory.CreateDirectory(OutputFolder);
            string fileName = $"{flow.participantId}_HeadMotion_{DateTime.Now:yyyyMMdd_HHmmss}_frames.csv";
            // UTF-8（BOM付き）：Excel で開いても日本語が文字化けしない（ExperimentLogger と同じ）
            _writer = new StreamWriter(Path.Combine(OutputFolder, fileName), false, new UTF8Encoding(true));
            _writer.WriteLine("frame,trial_time_s,r_deg,omega_deg_per_s," +
                              HeadMotionMeasurement.PerFrameColumn + "," + HeadMotionMeasurement.SmoothedColumn +
                              ",realtime_s,delta_time_s,hmd_update_time_s,refresh_hz,dropped_frames,present_count," +
                              "app_gpu_time,compositor_gpu_time,motion_to_photon," +
                              "time_base,omega_time_s,omega_unity_time_deg_per_s,alpha_unity_time_deg_per_s2");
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
                    SmoothAcceleration = _smoothPeaks.Acceleration,
                    SmoothDeceleration = _smoothPeaks.Deceleration,
                    LateFrames = _lateFrames,
                    DroppedFrames = _droppedFrames,
                });
            }
        }

        private void WriteFrame(float omega)
        {
            if (_writer == null) return;
            string alpha = _alpha.HasValue ? _alpha.Alpha.ToString("F1", Invariant) : "";
            string smooth = _smoothAlpha.HasValue ? _smoothAlpha.Alpha.ToString("F1", Invariant) : "";
            _writer.WriteLine(string.Format(Invariant, "{0},{1:F4},{2:F3},{3:F3},{4},{5},{6:F5},{7:F5},{8},{9},{10},{11},{12},{13},{14},{15},{16:F5},{17:F3},{18}",
                _frame, _current.Duration, flow.controller.RealYaw, omega, alpha, smooth,
                Time.realtimeSinceStartupAsDouble, Time.unscaledDeltaTime, Cell(flow.controller.headPose != null ? flow.controller.headPose.HmdLastUpdateTime : null, "F5"),
                Cell(_xr.RefreshRate, "F1"), Cell(_xr.DroppedFrames), Cell(_xr.FramePresentCount),
                Cell(_xr.AppGpuTime, "G5"), Cell(_xr.CompositorGpuTime, "G5"), Cell(_xr.MotionToPhoton, "G5"),
                flow.controller.UsesDisplayTime ? "display" : "unity", flow.controller.OmegaTime, flow.controller.OmegaUnityTime,
                _unityAlpha.HasValue ? _unityAlpha.Alpha.ToString("F1", Invariant) : ""));
            _frame++;
        }

        // 値が無い（null）なら空欄、あれば文字にする（CSV の1マス分）
        private static string Cell(double? value, string format) => value.HasValue ? value.Value.ToString(format, Invariant) : "";
        private static string Cell(float? value, string format) => value.HasValue ? value.Value.ToString(format, Invariant) : "";
        private static string Cell(int? value) => value.HasValue ? value.Value.ToString(Invariant) : "";

        /// <summary>
        /// このフレームが「遅れたフレーム」なら数えます。
        /// 遅れたフレーム：Unity のフレーム時間が、画面の更新 1.5 回分（72Hz なら約 21ms）より長いフレーム。
        /// 描画が1回分間に合わなかったことを表します（r の飛びの直前によく起きていた）。
        /// </summary>
        private void CountLateFrame()
        {
            if (_xr.RefreshRate.HasValue && _xr.RefreshRate.Value > 0f)
            {
                if (_lateFrames >= 0 && Time.unscaledDeltaTime > 1.5f / _xr.RefreshRate.Value) _lateFrames++;
            }
            else
            {
                _lateFrames = -1; // 画面の更新の速さが分からない（HMD が無いなど）
            }

            if (_xr.DroppedFrames.HasValue)
            {
                if (_droppedFrames >= 0) _droppedFrames += _xr.DroppedFrames.Value;
            }
            else
            {
                _droppedFrames = -1; // HMD のプラグインが報告しない
            }
        }

        /// <summary>遅れたフレーム・落ちたフレームの数を「遅れ 3・落ち 2」の形にします（分からない値は —）。</summary>
        private static string FrameIssues(int late, int dropped) =>
            $"遅れ {(late >= 0 ? late.ToString() : "—")}・落ち {(dropped >= 0 ? dropped.ToString() : "—")}";

        private void CloseLog()
        {
            if (_writer == null) return;
            _writer.Close();
            _writer = null;
        }

        // =================================================================
        // 表示
        // =================================================================

        /// <summary>いまの α を「350 °/秒²（加速）」のような文字にします（ほぼ止まっているときは —）。</summary>
        private static string DescribeCurrentAlpha(AngularAccelerationEstimator estimator, float omega)
        {
            if (estimator == null || !estimator.HasValue) return "—";
            int kind = AngularAccelerationEstimator.Classify(omega, estimator.Alpha, HeadMotionMeasurement.DefaultMinOmega);
            if (kind == 0) return "—（ほぼ止まっている）";
            return $"{Mathf.Abs(estimator.Alpha):F0} °/秒²（{(kind > 0 ? "加速" : "減速")}）";
        }

        private static string Peak(float value) => value > 0f ? $"{value:F0}" : "—";

        /// <summary>加速・減速のピークを「加速 500・減速 700（なめらか 400・600）」の形にします。</summary>
        private static string Peaks(float acc, float dec, float smoothAcc, float smoothDec) =>
            $"加速 {Peak(acc)}・減速 {Peak(dec)} °/秒²（なめらか {Peak(smoothAcc)}・{Peak(smoothDec)}）";

        /// <summary>VR の視界に出す文章を作ります（被験者が見るので、主に使う値だけ出す）。</summary>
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

            return $"【頭の動きの計測】\n\nいまの角速度　{Mathf.Abs(omega):F0} °/秒\nいまの角加速度　{DescribeCurrentAlpha(_alpha, omega)}\n\n{status}";
        }

        public override void DrawPanel()
        {
            var small = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true };
            float omega = flow.controller.Omega;
            GUILayout.Label("頭の動きの計測モード（標準角速度 ω_std と角加速度 α）");
            GUILayout.Label($"いまの |ω| = {Mathf.Abs(omega):F1} °/秒");
            GUILayout.Label(_xr.RefreshRate.HasValue
                ? $"HMD の画面の更新：{_xr.RefreshRate.Value:F0} Hz（1フレーム {1000f / _xr.RefreshRate.Value:F1} ms）"
                : "HMD の画面の更新：—（HMD が無い、または報告が無い）", small);
            GUILayout.Label($"いまの α = {DescribeCurrentAlpha(_alpha, omega)}　なめらか {DescribeCurrentAlpha(_smoothAlpha, omega)}", small);
            if (_measuring)
            {
                GUILayout.Label($"計測中 {_current.Duration:F1} 秒　平均 |ω| {_current.Average:F1}　ピーク " +
                                Peaks(_peaks.Acceleration, _peaks.Deceleration, _smoothPeaks.Acceleration, _smoothPeaks.Deceleration) +
                                "　" + FrameIssues(_lateFrames, _droppedFrames), small);
            }
            GUILayout.Label("トリガー（キーボードは T）を引いている間を1回の計測として、|ω| の平均と、加速・減速のピークを測ります。" +
                            "α は制御が受ける値（ω̄ の1フレームごとの差）、「なめらか」は比べるための値（5フレーム離れた差）です。" +
                            "「遅れ」は画面の更新 1.5 回分より長くかかったフレーム、「落ち」は HMD が報告した落ちたフレームの数です（r の飛びの原因を調べる用）。", small);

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
                                    Peaks(r.Acceleration, r.Deceleration, r.SmoothAcceleration, r.SmoothDeceleration) +
                                    "　" + FrameIssues(r.LateFrames, r.DroppedFrames), small);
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
                _folderSummary = HeadMotionMeasurement.Measure(files, AlphaDefinition.PerFrame, FrameCount);
                _folderSmoothSummary = HeadMotionMeasurement.Measure(files, AlphaDefinition.Smoothed, FrameCount);
                _summaryRequested = true;
            }
            if (_summaryRequested && _folderSummary == null)
            {
                GUILayout.Label("加速と減速のピークがある記録が、まだありません。", small);
            }
            else if (_folderSummary != null)
            {
                GUILayout.Label($"全 {_folderSummary.Files} 回の計測のピークの{string.Join("・", _folderSummary.Labels)}：", small);
                GUILayout.Label($"　α　　　{DescribeSummary(_folderSummary)}", small);
                if (_folderSmoothSummary != null) GUILayout.Label($"　なめらか {DescribeSummary(_folderSmoothSummary)}", small);
                GUILayout.Label("メニュー「反転の機械的サンプリング」は、上の α（制御が受ける値）を使います。", small);
            }
            GUILayout.Label($"保存先：{OutputFolder}", new GUIStyle(small) { fontSize = 12 });
        }

        /// <summary>集計を「加速 100・300・800、減速 …」の形にします。</summary>
        private static string DescribeSummary(MeasuredHeadMotion m)
        {
            string Join(float[] values) => string.Join("・", values.Select(v => v.ToString("F0", Invariant)));
            return $"加速 {Join(m.AccelerationAlphas)}、減速 {Join(m.DecelerationAlphas)} °/秒²";
        }
    }
}
