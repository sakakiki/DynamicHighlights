// =====================================================================
// OmegaTimingCheck.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   「ω の時刻を表示時刻にする修正」（2026-12-11。Core/DisplayClock.cs）が、HMD で正しく効いているかを
//   フレームログから確かめます。頭の動きの計測モードのログと、本番の試行のフレームログの両方に使えます。
//   Unity のメニュー「DynamicHighlights → ω の時刻の修正を確認」から呼びます（Editor/OmegaTimingCheckMenu.cs）。
//
// 【確かめること】（1つのログ = 1回の計測または1試行）
//   ① ω の時刻の基準：HMD を使っていれば、全フレームが display（表示時刻）になっているか
//   ② 時計の進み方：omega_time_s の1フレームの進みが 1 / refresh_hz と一致するか
//        （= 表示時刻を、HMD が報告する画面の更新の速さから組み立てているか）
//   ③ ω の計算：ログの r と omega_time_s から、制御と同じ計算（AngularVelocityEstimator）で ω を計算し直し、
//        ログの ω と一致するか
//        （= 制御が本当に表示時刻で ω を求めているか）
//   ④ 効果：修正後の ω と、修正前と同じ Unity の時刻で求めた ω（omega_unity_time_deg_per_s）を比べ、
//        跳ね（ω の2階差）と、制御が受ける α のピークが小さくなっているか
//   ⑤ 参考：描画が遅れたフレーム（refresh_hz が いちばん多い値より小さい）の数、r の飛びの数、時計のずれ
//
// 【他のファイルとの関係】
//   ExperimentLogger.cs・Modes/HeadMotionMeasurementMode.cs … 確かめるための列をログに書く
//   Editor/OmegaTimingCheckMenu.cs … フォルダのログを全部確かめて、結果を Markdown に書く
// =====================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace DynamicHighlights.Core
{
    /// <summary>1つのフレームログを確かめた結果です。</summary>
    public class OmegaTimingResult
    {
        public string File;              // ファイル名
        public string Problem;           // 読めなかったときの理由（読めたら null）
        public int Frames;               // フレーム数
        public int DisplayFrames;        // ω の時刻が display（表示時刻）のフレーム数
        public float NominalRefresh;     // いちばん多い画面の更新の速さ [Hz]（例：72）
        public int LateFrames;           // 描画が遅れたフレーム（refresh_hz < NominalRefresh）の数
        public int Jumps;                // r の飛び（前後のフレームの動きの中央値から 0.5° 以上ずれた）の数
        public int JumpsNearLate;        // そのうち、そのフレームか直前3フレームに遅れたフレームがあった数
        public double ClockStepError;    // ② omega_time_s の進みと 1/refresh_hz の差の最大 [秒]
        public double RecomputeError;    // ③ 計算し直した ω とログの ω の差の最大 [度/秒]
        public double JitterNew95;       // ④ 修正後の ω の2階差（跳ね）の 95% の値 [度/秒]
        public double JitterOld95;       //    修正前（Unity の時刻）の ω の跳ねの 95% の値
        public double JitterNewMax;      //    修正後の跳ねの最大
        public double JitterOldMax;      //    修正前の跳ねの最大
        public double AlphaPeakNew;      //    修正後の制御が受ける α のピーク [度/秒²]
        public double AlphaPeakOld;      //    修正前の α のピーク
        public double ClockDrift;        // ⑤ 表示時刻の進み − 現実（または Unity）の時刻の進み [秒]
        public bool HasComparisonColumns;// 確かめるための列（2026-12-11 の修正で追加）があったか

        /// <summary>① 全フレームが表示時刻か</summary>
        public bool AllDisplay => Frames > 0 && DisplayFrames == Frames;
        /// <summary>② 時計が 1/refresh_hz で進んでいるか（ログの丸め 0.00001 秒を見込んで 0.0001 秒まで許す）</summary>
        public bool ClockOk => ClockStepError <= 1e-4;
        /// <summary>③ ω が表示時刻で求められているか（ログの丸め（r は 0.001°）を見込んで 0.15°/秒まで許す）</summary>
        public bool OmegaOk => RecomputeError <= 0.15;
        /// <summary>④ 修正前より跳ねが小さいか（遅れたフレームが無いと差が出ないので、そのときは同じでもよい）</summary>
        public bool ImprovedOrEqual => JitterNew95 <= JitterOld95 + 1e-6 && JitterNewMax <= JitterOldMax + 1e-6;
    }

    /// <summary>ω の時刻の修正が正しく効いているかを、フレームログから確かめます。</summary>
    public static class OmegaTimingCheck
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        /// <summary>止まっているとみなす速さ [度/秒]。これより遅いフレームでは α のピークを数えない</summary>
        public const float MinOmega = 5f;

        /// <summary>1つのフレームログを確かめます。frameCount は ω の平均のフレーム数 N です。</summary>
        public static OmegaTimingResult Analyze(string path, int frameCount = 5)
        {
            var result = new OmegaTimingResult { File = Path.GetFileName(path) };
            string[] lines = File.ReadAllLines(path);
            if (lines.Length < 2) { result.Problem = "データがありません"; return result; }

            string[] header = lines[0].Trim('﻿').Split(',');
            int Col(string name) => Array.IndexOf(header, name);
            int cTime = Col("trial_time_s"), cR = Col("r_deg"), cOmega = Col("omega_deg_per_s");
            int cBase = Col("time_base"), cT = Col("omega_time_s"), cOld = Col("omega_unity_time_deg_per_s");
            int cRefresh = Col("refresh_hz"), cReal = Col("realtime_s");
            result.HasComparisonColumns = cBase >= 0 && cT >= 0 && cOld >= 0 && cRefresh >= 0;
            if (cTime < 0 || cR < 0 || cOmega < 0 || !result.HasComparisonColumns)
            {
                result.Problem = "確かめるための列（time_base, omega_time_s, omega_unity_time_deg_per_s, refresh_hz）がありません（修正前のログ）";
                return result;
            }

            // ---- 読む ----
            var unity = new List<double>(); var r = new List<double>(); var omega = new List<double>();
            var display = new List<double>(); var old = new List<double>(); var refresh = new List<double>();
            var real = new List<double>(); var isDisplay = new List<bool>();
            for (int i = 1; i < lines.Length; i++)
            {
                string[] c = lines[i].Split(',');
                if (c.Length < header.Length) continue;
                unity.Add(Num(c[cTime])); r.Add(Num(c[cR])); omega.Add(Num(c[cOmega]));
                display.Add(Num(c[cT])); old.Add(Num(c[cOld])); refresh.Add(Num(c[cRefresh]));
                real.Add(cReal >= 0 ? Num(c[cReal]) : double.NaN);
                isDisplay.Add(c[cBase] == "display");
            }
            int n = r.Count;
            result.Frames = n;
            foreach (bool d in isDisplay) if (d) result.DisplayFrames++;
            if (n < frameCount + 3) { result.Problem = "フレームが少なすぎます"; return result; }

            // ---- ⑤ いちばん多い画面の更新の速さと、遅れたフレーム ----
            var counts = new Dictionary<double, int>();
            foreach (double hz in refresh) if (!double.IsNaN(hz)) counts[hz] = counts.TryGetValue(hz, out int k) ? k + 1 : 1;
            double nominal = 0; int best = 0;
            foreach (var pair in counts) if (pair.Value > best) { best = pair.Value; nominal = pair.Key; }
            result.NominalRefresh = (float)nominal;
            var late = new bool[n];
            for (int i = 0; i < n; i++)
            {
                late[i] = !double.IsNaN(refresh[i]) && nominal > 0 && refresh[i] < nominal - 0.5;
                if (late[i]) result.LateFrames++;
            }

            // r の飛び：1フレームの動きが、前後2フレームずつの動きの中央値から 0.5° 以上ずれたもの
            var step = new double[n];
            for (int i = 1; i < n; i++) step[i] = r[i] - r[i - 1];
            for (int i = 3; i < n - 2; i++)
            {
                var around = new List<double> { step[i - 2], step[i - 1], step[i + 1], step[i + 2] };
                around.Sort();
                double median = (around[1] + around[2]) / 2;
                if (Math.Abs(step[i] - median) <= 0.5) continue;
                result.Jumps++;
                for (int j = Math.Max(0, i - 3); j <= i; j++) if (late[j]) { result.JumpsNearLate++; break; }
            }

            // ---- ② 時計の進み方（表示時刻のフレームだけ）----
            for (int i = 1; i < n; i++)
            {
                if (!isDisplay[i] || !isDisplay[i - 1] || double.IsNaN(refresh[i]) || refresh[i] <= 1) continue;
                double expected = ExpectedStep(refresh[i], nominal);
                result.ClockStepError = Math.Max(result.ClockStepError, Math.Abs(display[i] - display[i - 1] - expected));
            }

            // ---- ③ ω を計算し直す：制御と同じ計算機（直近 N フレームの「1フレームの角速度 Δr/ΔT」の単純平均）に、
            //      ログの r と表示時刻 T を入れる ----
            // ログの最初の N フレームは、ログより前のフレームも平均に入っているので比べない
            var estimator = new AngularVelocityEstimator(frameCount);
            for (int i = 0; i < n; i++)
            {
                estimator.AddSample(display[i], (float)r[i]);
                if (i <= frameCount) continue;
                result.RecomputeError = Math.Max(result.RecomputeError, Math.Abs(estimator.Omega - omega[i]));
            }

            // ---- ④ 修正前と後の比べ ----
            // 最初の N + 2 フレームは比べない（リセンター直後は ω の平均がたまっていく途中で、修正前も後も 0 から上がるため）
            int first = frameCount + 2;
            var jitterNew = new List<float>(); var jitterOld = new List<float>();
            for (int i = first; i < n; i++)
            {
                jitterNew.Add((float)Math.Abs(omega[i] - 2 * omega[i - 1] + omega[i - 2]));
                jitterOld.Add((float)Math.Abs(old[i] - 2 * old[i - 1] + old[i - 2]));
            }
            jitterNew.Sort(); jitterOld.Sort();
            result.JitterNew95 = HeadMotionMeasurement.Percentile(jitterNew, 95f);
            result.JitterOld95 = HeadMotionMeasurement.Percentile(jitterOld, 95f);
            result.JitterNewMax = jitterNew.Count > 0 ? jitterNew[jitterNew.Count - 1] : 0;
            result.JitterOldMax = jitterOld.Count > 0 ? jitterOld[jitterOld.Count - 1] : 0;
            for (int i = first; i < n; i++)
            {
                double dtNew = display[i] - display[i - 1], dtOld = unity[i] - unity[i - 1];
                if (dtNew > 1e-6 && Math.Abs(omega[i]) >= MinOmega)
                    result.AlphaPeakNew = Math.Max(result.AlphaPeakNew, Math.Abs((omega[i] - omega[i - 1]) / dtNew));
                if (dtOld > 1e-6 && Math.Abs(old[i]) >= MinOmega)
                    result.AlphaPeakOld = Math.Max(result.AlphaPeakOld, Math.Abs((old[i] - old[i - 1]) / dtOld));
            }

            // ---- ⑤ 時計のずれ：表示時刻の進み − 現実の時刻（無ければ Unity の時刻）の進み ----
            bool hasReal = !double.IsNaN(real[0]) && !double.IsNaN(real[n - 1]);
            double reference = hasReal ? real[n - 1] - real[0] : unity[n - 1] - unity[0];
            result.ClockDrift = (display[n - 1] - display[0]) - reference;
            return result;
        }

        /// <summary>
        /// refresh_hz から、1フレームで表示時刻が進むはずの時間 [秒] を返します。
        /// 以前のログは refresh_hz を小数1桁で書いていた（72 ÷ 7 = 10.2857… が 10.3 になる）ので、
        /// 「いちばん多い値 ÷ 整数」に近ければ、その丸める前の値を使います。
        /// </summary>
        public static double ExpectedStep(double refresh, double nominal)
        {
            if (nominal > 0)
            {
                double k = Math.Round(nominal / refresh);
                if (k >= 1 && Math.Abs(nominal / k - refresh) < 0.06) return k / nominal;
            }
            return 1.0 / refresh;
        }

        private static double Num(string text) =>
            double.TryParse(text, NumberStyles.Float, Invariant, out double v) ? v : double.NaN;

        /// <summary>結果の一覧を、読みやすい Markdown の文章にします。</summary>
        public static string ToMarkdown(IList<OmegaTimingResult> results, string title)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# {title}");
            sb.AppendLine();
            sb.AppendLine($"作成：{DateTime.Now:yyyy-MM-dd HH:mm}");
            sb.AppendLine();
            sb.AppendLine("ω の時刻を表示時刻にする修正（2026-12-11）が、HMD で正しく効いているかを確かめた結果です。");
            sb.AppendLine("各列の意味は、表の下の説明を見てください。");
            sb.AppendLine();
            sb.AppendLine("| ファイル | 判定 | フレーム | ①表示時刻 | ②時計の誤差 [ms] | ③ω の誤差 [°/秒] | ④跳ね 95% 修正前→後 | ④跳ね 最大 修正前→後 | ④α のピーク 修正前→後 [°/秒²] | ⑤遅れたフレーム | ⑤r の飛び（遅れの直後） | ⑤時計のずれ [ms] |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
            int ok = 0, checkedCount = 0;
            foreach (OmegaTimingResult x in results)
            {
                if (x.Problem != null)
                {
                    sb.AppendLine($"| {x.File} | — | {x.Frames} | {x.Problem} | | | | | | | | |");
                    continue;
                }
                checkedCount++;
                bool pass = x.AllDisplay && x.ClockOk && x.OmegaOk && x.ImprovedOrEqual;
                if (pass) ok++;
                string F(double v, string f) => v.ToString(f, Invariant);
                sb.AppendLine($"| {x.File} | {(pass ? "OK" : "**要確認**")} | {x.Frames} | {x.DisplayFrames}/{x.Frames}{(x.AllDisplay ? "" : " **×**")} | " +
                              $"{F(x.ClockStepError * 1000, "F3")}{(x.ClockOk ? "" : " **×**")} | {F(x.RecomputeError, "F3")}{(x.OmegaOk ? "" : " **×**")} | " +
                              $"{F(x.JitterOld95, "F2")} → {F(x.JitterNew95, "F2")} | {F(x.JitterOldMax, "F1")} → {F(x.JitterNewMax, "F1")}{(x.ImprovedOrEqual ? "" : " **×**")} | " +
                              $"{F(x.AlphaPeakOld, "F0")} → {F(x.AlphaPeakNew, "F0")} | {x.LateFrames}（{F(x.NominalRefresh, "F0")} Hz 未満） | " +
                              $"{x.Jumps}（{x.JumpsNearLate}） | {F(x.ClockDrift * 1000, "F1")} |");
            }
            sb.AppendLine();
            sb.AppendLine($"**まとめ：確かめた {checkedCount} 件のうち {ok} 件が OK。**");
            sb.AppendLine();
            sb.AppendLine("## 列の意味と、正しく動いているときの目安");
            sb.AppendLine();
            sb.AppendLine("- **①表示時刻**：ω の時刻が表示時刻（time_base = display）だったフレームの数。HMD を使っていれば全フレーム。違えば、HMD が使われていないか、修正が効いていない。");
            sb.AppendLine("- **②時計の誤差**：1フレームで表示時刻が進んだ量と 1/refresh_hz の差の最大。0.1 ms 以下なら、表示時刻を HMD の画面の更新の速さから組み立てている。");
            sb.AppendLine("- **③ω の誤差**：ログの r と表示時刻から、制御と同じ計算（直近5フレームの「1フレームの角速度」の平均）で ω を計算し直し、ログの ω と比べた差の最大。0.15°/秒 以下なら、制御は表示時刻で ω を求めている。");
            sb.AppendLine("- **④跳ね**：ω の2階差（|ωₙ − 2ωₙ₋₁ + ωₙ₋₂|）。頭はなめらかに動くので、小さいほど時刻が正しい。修正前（Unity の時刻で求めた ω）より小さければ効いている。描画が遅れたフレームが無い計測では、前後がほぼ同じになる。");
            sb.AppendLine("- **④α のピーク**：制御が受ける α（ω の1フレームの変化 ÷ 時間）のいちばん大きい値（|ω| < 5°/秒は除く）。修正前は描画の遅れで 1000〜2400 に跳ねていた。");
            sb.AppendLine("- **⑤遅れたフレーム**：refresh_hz が、いちばん多い値（ふつうは 72）より小さかったフレームの数。描画が間に合わなかった回数。");
            sb.AppendLine("- **⑤r の飛び**：1フレームの動きが、前後のフレームの動きから 0.5° 以上ずれた数（かっこ内は、そのうち直前3フレーム以内に遅れたフレームがあった数）。飛び自体は HMD の仕組みで修正後も起きる（r は表示時刻の頭の向きなので正しい）。修正で直るのは ω の跳ね。");
            sb.AppendLine("- **⑤時計のずれ**：表示時刻の進みと、現実の時刻の進みの差。5秒で数十 ms 程度なら問題ない（ω は約 70 ms の差しか使わない）。");
            return sb.ToString();
        }
    }
}
