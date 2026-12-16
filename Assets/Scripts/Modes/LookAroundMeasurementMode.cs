// =====================================================================
// LookAroundMeasurementMode.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   「見回し方3パターンの計測モード」です。被験者に3通りの見回し方をしてもらい、
//   頭の角速度 ω と角加速度 α を測ります（制御はかけません。頭の向き = 見える向き）。
//
// 【1回の計測の流れ】
//   待機     … 視界に指示を出す。被験者が正面を向いてトリガーを引く（実験者のボタンでもよい）
//   カウント … 「正面を向いてください 3・2・1」。終わった瞬間の向きを正面（r = 0°）にする
//   計測中   … 視界の文字を消して、左右に円柱（黄色い筒と青い箱）を置く。設定の秒数（初期値 15 秒）で自動で終了
//   → 次の回の待機へ。全部終わると「終わりです」
//
// 【順番】Core/LookAroundPlan.cs（指定なしが最初。残りの2つは被験者ID の奇数・偶数で入れ替え）
//
// 【保存するもの】ExperimentData/LookAround/ の中
//   raw/被験者ID_パターン_何回目_日時_frames.csv … 1回の計測の全フレーム（これが元データ。書き換えない）
//   analysis/…_analysis.csv、summary_trials.csv、summary_patterns.csv、
//   summary_phases_trials.csv、summary_phases.csv（区間ごと） … 1回終わるたびに作り直す
//   raw/excluded/ … 「取り直す」で使わないことにした記録
//
// 【途中で止めたとき】
//   同じ被験者ID でモードを始め直すと、記録が残っている回は飛ばして、続きから行います。
//
// 【他のファイルとの関係】
//   GazeDirectionController（r と ω）、ControllerInput（トリガー）、flow.targets（円柱）、
//   Core/LookAroundPlan.cs（順番と指示）、Core/LookAroundAnalysis.cs（ω と α の計算・集計）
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
    /// 見回し方3パターンの角速度・角加速度を計測するモードです。
    /// </summary>
    public class LookAroundMeasurementMode : ExperimentModeBase
    {
        /// <summary>いま何をしているか</summary>
        public enum Phase
        {
            Waiting,   // 次の回の開始待ち
            Countdown, // 正面を向いてもらっている
            Recording, // 計測中
            Finished,  // 全部終わった
        }

        /// <summary>計測データを置くフォルダの名前（ExperimentData の中）</summary>
        public const string FolderName = "LookAround";

        [Tooltip("トリガーを引いてから計測が始まるまでの秒数")]
        public float countdownSeconds = 3f;

        public override string ModeName => "見回し方3パターンの計測（ω・α）";

        public Phase CurrentPhase { get; private set; }

        /// <summary>次に（またはいま）計測する回。全部終わったら null。</summary>
        public LookTrial? CurrentTrial => _index < _plan.Count ? _plan[_index] : (LookTrial?)null;

        public string OutputFolder => Path.Combine(flow.logger.OutputDirectory, FolderName);

        private string RawFolder => Path.Combine(OutputFolder, LookAroundAnalysis.RawFolder);

        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        private List<LookTrial> _plan = new List<LookTrial>();
        private readonly List<string> _files = new List<string>(); // 回ごとの記録ファイル（まだなら null）
        private List<LookTrialSummary> _summaries = new List<LookTrialSummary>();
        private int _index;          // _plan の何番目か
        private bool _swapOrder;     // 残り2パターンの順番を入れ替えるか（実験者のボタン）
        private float _phaseTime;    // カウントダウン・計測の経過時間 [秒]
        private bool _skipFrame;     // リセンターしたフレームは記録しない
        private StreamWriter _writer;
        private string _partialPath; // 書きかけのファイル（最後まで取れたら名前を変える）
        private int _frame;
        private string _message = "";

        private float Duration => flow.config.lookAroundSeconds;

        public override string NotReadyReason
        {
            get
            {
                string reason = base.NotReadyReason;
                if (reason != "") return reason;
                return flow.logger == null ? "ExperimentLogger が見つかりません。" : "";
            }
        }

        // =================================================================
        // モードの開始と終了
        // =================================================================

        public override void Begin()
        {
            base.Begin();
            Time.timeScale = 1f;
            _swapOrder = false;
            _message = "";
            _summaries = new List<LookTrialSummary>();
            flow.controller.Recenter();
            LoadProgress();
        }

        public override void End()
        {
            DiscardRecording();
            base.End();
        }

        private void OnDisable()
        {
            DiscardRecording(); // Play を止めたときの書きかけのファイルを捨てる
        }

        /// <summary>この被験者の予定を作り、すでに記録がある回を調べて、続きの回にします。</summary>
        private void LoadProgress()
        {
            _plan = LookAroundPlan.Build(ExperimentPlan.ExtractNumber(flow.participantId), _swapOrder,
                                         flow.config.lookAroundTrialsPerPattern);
            _files.Clear();
            List<LookRecording> done = LookAroundAnalysis.ReadAll(OutputFolder)
                .Where(r => r.Participant == ParticipantId).ToList();
            foreach (LookTrial trial in _plan)
            {
                LookRecording found = done.LastOrDefault(r => r.Pattern == trial.Pattern && r.Trial == trial.Trial);
                _files.Add(found != null ? Path.Combine(RawFolder, found.FileName) : null);
            }
            MoveToNextUnrecorded();
            if (done.Count > 0)
            {
                _message = $"{ParticipantId} の記録が {done.Count} 回分あるので、続きから行います。別の人なら、終了して被験者ID を変えてください。";
                Aggregate();
            }
            CurrentPhase = CurrentTrial.HasValue ? Phase.Waiting : Phase.Finished;
        }

        private void MoveToNextUnrecorded()
        {
            _index = _files.FindIndex(f => f == null);
            if (_index < 0) _index = _plan.Count;
        }

        /// <summary>ファイル名と CSV に使える形にした被験者ID</summary>
        private string ParticipantId
        {
            get
            {
                string id = string.IsNullOrWhiteSpace(flow.participantId) ? "unknown" : flow.participantId.Trim();
                foreach (char c in Path.GetInvalidFileNameChars()) id = id.Replace(c, '-');
                return id.Replace(',', '-');
            }
        }

        // =================================================================
        // 毎フレーム
        // =================================================================

        // GazeDirectionController（実行順 -100）の LateUpdate の後に呼ばれるので、このフレームの r と ω を読める
        private void LateUpdate()
        {
            if (!IsActive) return;

            switch (CurrentPhase)
            {
                case Phase.Waiting:
                    if (flow.controllerInput.ConfirmPressedThisFrame) StartTrial();
                    break;

                case Phase.Countdown:
                    _phaseTime += Time.unscaledDeltaTime;
                    if (_phaseTime >= countdownSeconds) StartRecording();
                    break;

                case Phase.Recording:
                    if (_skipFrame)
                    {
                        _skipFrame = false;
                        break;
                    }
                    if (_frame > 0) _phaseTime += Time.unscaledDeltaTime;
                    WriteFrame();
                    if (_phaseTime >= Duration) FinishRecording();
                    break;
            }

            ShowDisplay();
        }

        // =================================================================
        // 操作（パネルのボタンとテストから呼ぶ）
        // =================================================================

        /// <summary>次の回を始めます（カウントダウンに入る）。</summary>
        public void StartTrial()
        {
            if (CurrentPhase != Phase.Waiting || !CurrentTrial.HasValue) return;
            _phaseTime = 0f;
            _message = "";
            CurrentPhase = Phase.Countdown;
        }

        /// <summary>カウントダウンや計測を中止して、同じ回の待機に戻ります（書きかけは捨てます）。</summary>
        public void CancelTrial()
        {
            if (CurrentPhase != Phase.Countdown && CurrentPhase != Phase.Recording) return;
            DiscardRecording();
            flow.ResetScene();
            CurrentPhase = Phase.Waiting;
        }

        /// <summary>直前に記録した回を使わないことにして（excluded に移して）、取り直せるようにします。</summary>
        public void RedoLast()
        {
            if (CurrentPhase != Phase.Waiting && CurrentPhase != Phase.Finished) return;
            int last = _files.FindLastIndex(f => f != null);
            if (last < 0) return;

            try
            {
                string excluded = Path.Combine(RawFolder, "excluded");
                Directory.CreateDirectory(excluded);
                File.Move(_files[last], Path.Combine(excluded, Path.GetFileName(_files[last])));
            }
            catch (IOException e)
            {
                _message = $"記録を移せませんでした（開いているファイルを閉じてください）：{e.Message}";
                return;
            }
            _files[last] = null;
            MoveToNextUnrecorded();
            CurrentPhase = Phase.Waiting;
            _message = "";
            Aggregate();
        }

        /// <summary>記録をすべて集計し直します。</summary>
        public void Aggregate()
        {
            try
            {
                _summaries = LookAroundAnalysis.Aggregate(OutputFolder, flow.config.velocityFrameCount,
                                                          flow.config.lookAroundSmoothingHalfWindow,
                                                          flow.config.lookAroundSteadyTolerance);
            }
            catch (IOException e)
            {
                _message = $"集計を書けませんでした。summary の CSV を Excel で開いていたら閉じて、「集計し直す」を押してください。（{e.Message}）";
            }
        }

        // =================================================================
        // 記録
        // =================================================================

        private void StartRecording()
        {
            LookTrial trial = _plan[_index];
            Directory.CreateDirectory(RawFolder);
            string fileName = $"{ParticipantId}_{LookAroundPlan.Key(trial.Pattern)}_{trial.Trial}_{DateTime.Now:yyyyMMdd_HHmmss}_frames.csv";
            _partialPath = Path.Combine(RawFolder, fileName + ".partial"); // 最後まで取れるまでは集計に入れない
            _writer = new StreamWriter(_partialPath, false, new UTF8Encoding(true));
            _writer.WriteLine(LookAroundAnalysis.RawHeader);

            flow.controller.Recenter(); // いま向いている方向を正面にする（反映されるのは次のフレーム）
            ShowObjects();
            _skipFrame = true;
            _frame = 0;
            _phaseTime = 0f;
            CurrentPhase = Phase.Recording;
        }

        /// <summary>円柱（黄色い筒）を右に、青い箱を左に置きます。角度は見どころの方向 φ と同じ。</summary>
        private void ShowObjects()
        {
            foreach (TargetObject target in flow.targets)
            {
                target.SetVisible(true);
                target.ResetMeasurement();
                target.PlaceAtYaw(target.targetId == ExperimentPlan.HighlightTargetId ? flow.config.Phi : -flow.config.Phi);
            }
        }

        private void WriteFrame()
        {
            if (_writer == null) return;
            LookTrial trial = _plan[_index];
            GazeDirectionController controller = flow.controller;
            Quaternion q = Quaternion.identity;
            if (controller.headPose != null) controller.headPose.TryGetRotation(out q);

            XRFrameSample xr = XRFrameStats.Read();
            string late = xr.RefreshRate.HasValue && xr.RefreshRate.Value > 0f
                ? (Time.unscaledDeltaTime > 1.5f / xr.RefreshRate.Value ? "1" : "0") // 画面の更新 1.5 回分より長い
                : "";

            _writer.WriteLine(string.Join(",",
                ParticipantId, LookAroundPlan.Key(trial.Pattern),
                trial.Trial.ToString(Invariant), trial.Order.ToString(Invariant), _frame.ToString(Invariant),
                _phaseTime.ToString("F4", Invariant), controller.OmegaTime.ToString("F5", Invariant),
                controller.UsesDisplayTime ? "display" : "unity",
                controller.RealYaw.ToString("F4", Invariant), controller.Pitch.ToString("F3", Invariant),
                q.x.ToString("F6", Invariant), q.y.ToString("F6", Invariant), q.z.ToString("F6", Invariant), q.w.ToString("F6", Invariant),
                controller.Omega.ToString("F3", Invariant), Time.unscaledDeltaTime.ToString("F5", Invariant),
                xr.RefreshRate.HasValue ? xr.RefreshRate.Value.ToString("F2", Invariant) : "", late,
                xr.DroppedFrames.HasValue ? xr.DroppedFrames.Value.ToString(Invariant) : ""));
            _frame++;
        }

        private void FinishRecording()
        {
            _writer.Close();
            _writer = null;
            string path = _partialPath.Substring(0, _partialPath.Length - ".partial".Length);
            File.Move(_partialPath, path);
            _partialPath = null;

            _files[_index] = path;
            MoveToNextUnrecorded();
            flow.ResetScene(); // 円柱を隠す
            CurrentPhase = CurrentTrial.HasValue ? Phase.Waiting : Phase.Finished;
            Aggregate();
        }

        // 書きかけの記録を閉じて消す
        private void DiscardRecording()
        {
            if (_writer != null)
            {
                _writer.Close();
                _writer = null;
            }
            if (_partialPath != null && File.Exists(_partialPath)) File.Delete(_partialPath);
            _partialPath = null;
        }

        // =================================================================
        // 表示
        // =================================================================

        /// <summary>VR の視界の表示（被験者が見る）。計測中は、動きに影響しないように何も出しません。</summary>
        private void ShowDisplay()
        {
            switch (CurrentPhase)
            {
                case Phase.Waiting:
                    LookTrial trial = _plan[_index];
                    string previous = _index > 0 ? "いまの回は終わりです。\n\n" : "";
                    flow.headDisplay.Show(
                        $"【見回しの計測　{trial.Order} / {_plan.Count}】\n\n{previous}次の指示：\n" +
                        $"「{LookAroundPlan.Instruction(trial.Pattern)}」\n\n" +
                        $"正面を向いてトリガーを引くと始まります。\n（{Duration:F0} 秒で終わります）");
                    break;

                case Phase.Countdown:
                    LookTrial next = _plan[_index];
                    flow.headDisplay.Show(
                        $"正面を向いてください\n\n{Mathf.CeilToInt(countdownSeconds - _phaseTime)}\n\n" +
                        $"「{LookAroundPlan.Instruction(next.Pattern)}」");
                    break;

                case Phase.Recording:
                    flow.headDisplay.Hide();
                    break;

                case Phase.Finished:
                    flow.headDisplay.Show("計測は終わりです。\nありがとうございました。");
                    break;
            }
        }

        public override void DrawPanel()
        {
            var small = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
            var large = new GUIStyle(GUI.skin.label) { fontSize = 22, fontStyle = FontStyle.Bold, wordWrap = true };

            GUILayout.Label($"見回し方3パターンの計測　被験者：{ParticipantId}");
            if (CurrentTrial.HasValue)
            {
                LookTrial trial = CurrentTrial.Value;
                GUILayout.Label($"指示：「{LookAroundPlan.Instruction(trial.Pattern)}」", large);
                GUILayout.Label($"{trial.Order}/{_plan.Count} 回目：{LookAroundPlan.Name(trial.Pattern)}（{trial.Trial} 回目）");
            }

            switch (CurrentPhase)
            {
                case Phase.Waiting:
                    if (GUILayout.Button("開始（被験者のトリガーでも始まります）", GUILayout.Height(32))) StartTrial();
                    if (_files.All(f => f == null) &&
                        GUILayout.Button("「穏やかに」と「素早く」の順番を入れ替える"))
                    {
                        _swapOrder = !_swapOrder;
                        LoadProgress();
                    }
                    break;
                case Phase.Countdown:
                    GUILayout.Label("状態：正面を向いてもらっています");
                    if (GUILayout.Button("中止", GUILayout.Height(28))) CancelTrial();
                    break;
                case Phase.Recording:
                    GUILayout.Label($"状態：計測中　{_phaseTime:F1} / {Duration:F0} 秒　いまの |ω| {Mathf.Abs(flow.controller.Omega):F0} °/秒");
                    if (GUILayout.Button("中止して取り直す", GUILayout.Height(28))) CancelTrial();
                    break;
                case Phase.Finished:
                    GUILayout.Label("この被験者の計測はすべて終わりました。");
                    break;
            }

            // 予定の一覧（済んだ回に ✓）
            GUILayout.Label(string.Join("　", _plan.Select((t, i) =>
                (_files[i] != null ? "✓" : "・") + LookAroundPlan.Name(t.Pattern) + t.Trial)), small);

            if ((CurrentPhase == Phase.Waiting || CurrentPhase == Phase.Finished) && _files.Any(f => f != null))
            {
                if (GUILayout.Button("直前の回を取り直す")) RedoLast();
                if (GUILayout.Button("集計し直す")) Aggregate();
                DrawResults(small);
            }

            if (_message != "") GUILayout.Label(_message, small);
            GUILayout.Label($"保存先：{OutputFolder}", new GUIStyle(small) { fontSize = 12 });
        }

        /// <summary>この被験者の、回ごとの結果（取り直すかの判断に使う）。値は smooth（揺れを除いた推定値）。</summary>
        private void DrawResults(GUIStyle style)
        {
            GUILayout.Label("結果：平均 |ω| [°/秒]　／　平均 |α| [°/秒²]（smooth・model・raw）　／　遅れたフレーム", style);
            foreach (var group in _summaries.Where(s => s.Recording.Participant == ParticipantId)
                                            .GroupBy(s => s.Recording.FileName))
            {
                LookTrialSummary Of(MotionSource source) => group.First(s => s.Source == source);
                LookRecording r = group.First().Recording;
                GUILayout.Label($"　{LookAroundPlan.Name(r.Pattern)}{r.Trial}：{Of(MotionSource.Smooth).Stats.MeanAbsOmega:F0}　／　" +
                                $"{Of(MotionSource.Smooth).Stats.MeanAbsAlpha:F0}・{Of(MotionSource.Model).Stats.MeanAbsAlpha:F0}・" +
                                $"{Of(MotionSource.Raw).Stats.MeanAbsAlpha:F0}　／　{(r.LateFrames >= 0 ? r.LateFrames.ToString() : "—")}", style);
            }
        }
    }
}
