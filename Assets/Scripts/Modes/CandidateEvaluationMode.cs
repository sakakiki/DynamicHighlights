// =====================================================================
// CandidateEvaluationMode.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   「影響度候補値評価モード」です。動的制御の「角速度の影響度 k」の候補を、本番と同じ鑑賞で見比べて
//   10点満点で採点してもらい、本番で使う k を絞り込むために使います。
//
// 【流れ】
//   ① 基準 … 制御なしで6試行（3パターン × 左右1回）。「これを 5 点とします」と伝える。採点はしない。
//   ② 候補 … 候補の k を、1周の中で重ならないようにシャッフルした順番で、動的制御で6試行ずつ。
//   ③ 回答 … 6試行が終わるたびに、HMD を外してアンケートに答える（回答は Excel に記録する）。
//              実験者は、パネルの「何番目 / 全体」と k を書き留めて、Enter で次に進む。
//              設定の Candidate Score In Vr をオンにすると、代わりに視界の中の画面で「見やすさ」を 0〜10 点で採点する
//              （スティックの左右・キーボードの ← → で点数を変え、トリガー・Enter・T で決定する）。
//   ④ 候補の一覧を、設定の回数（candidateRounds）だけ繰り返す。
//
//   試行の開始と終了は、本番と同じく実験者の Space キーです。
//
// 【保存するデータ】
//   ExperimentData/Candidate_評価者ID_日時.csv       … 1行 = 1まとまり（k の順番の記録。VR で採点しないときは score が空欄）
//   ExperimentData/CandidateEval_…_frames.csv       … 各試行のフレームログ（本番と同じ形）
//   集計と棒グラフは、メニュー「DynamicHighlights → 候補値評価を集計」で行います。
//   Setup 画面の「体験のみ」から始めたときは、同じ流れで、どのファイルも作りません。
//
// 【他のファイルとの関係】
//   RateLimitEvaluationMode（同じ流れで、k の代わりに s の変化の上限 L を比べる。このクラスを継承する）、
//   CandidateEvaluationPlan（順番と試行）、ExperimentFlow（試行の準備・注視の計測）、
//   ExperimentLogger（フレームログ）、ControllerInput（採点の操作）、CandidateScores（集計）を使います。
// =====================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DynamicHighlights.Core;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DynamicHighlights
{
    /// <summary>
    /// 影響度の候補を見比べて評価するモードです。
    /// </summary>
    public class CandidateEvaluationMode : ExperimentModeBase
    {
        /// <summary>モードの中の状態</summary>
        public enum Phase
        {
            Waiting,  // 次の試行の開始待ち
            Running,  // 試行中
            Scoring,  // 回答中（アンケート、または VR 内の採点）
            Finished, // すべて終了
        }

        /// <summary>6試行のまとまり1つ分（基準または候補）</summary>
        private class EvaluationSet
        {
            public bool IsBaseline;
            public CandidateItem Item;       // 候補の情報（基準では使わない）
            public List<PlannedTrial> Trials;
        }

        private const int BaselineScore = 5;  // 基準（制御なし）の点数
        private const int MaxScore = 10;
        private const float ConfirmDelay = 0.5f; // 採点の画面が出てすぐの押し間違いを防ぐ時間 [秒]

        public override string ModeName => "影響度候補値評価";

        // -----------------------------------------------------------------
        // 「何を比べるか」で変わる部分。L の比較（RateLimitEvaluationMode）はここを書き換えます。
        // -----------------------------------------------------------------

        /// <summary>比べる候補の一覧（k の比較では影響度 k）</summary>
        protected virtual float[] Candidates => flow.config.candidateInfluences;

        /// <summary>候補の値 value を見せる試行の視聴条件</summary>
        protected virtual ConditionSpec CandidateCondition(float value) =>
            new ConditionSpec(ViewingCondition.DynamicControl, value);

        /// <summary>候補の値 value を見せる試行に、条件のほかの設定を入れます（k の比較では何もしない）。</summary>
        protected virtual void SetupCandidateTrial(PlannedTrial trial, float value)
        {
        }

        /// <summary>候補の値の表示（実験者パネル用）</summary>
        protected virtual string DescribeCandidate(float value) => $"k = {value:0.#####}";

        /// <summary>順番の記録の CSV のファイル名の先頭</summary>
        protected virtual string ScoreFilePrefix => "Candidate_";

        /// <summary>フレームログのファイル名の先頭</summary>
        protected virtual string FrameFilePrefix => "CandidateEval_";

        /// <summary>順番の記録の CSV の見出し</summary>
        protected virtual string ScoreHeader => CandidateScores.Header;

        /// <summary>順番の記録の CSV に書く候補の値</summary>
        protected virtual string CandidateText(float value) => value.ToString("0.#####", CultureInfo.InvariantCulture);

        /// <summary>順番の記録の CSV の行の最後に足す列（k の比較では無し）</summary>
        protected virtual string ExtraColumns => "";

        /// <summary>VR 内の画面で点数を付けるか（オフならアンケートに答える）</summary>
        private bool ScoreInVr => flow.config.candidateScoreInVr;

        /// <summary>いまの状態</summary>
        public Phase CurrentPhase { get; private set; } = Phase.Finished;

        /// <summary>採点を書き込んでいる CSV ファイル</summary>
        public string ScoreFilePath { get; private set; } = "";

        private List<EvaluationSet> _sets = new List<EvaluationSet>();
        private int _setIndex;
        private int _trialIndex;
        private float _trialTime;
        private int _score;
        private float _scoringStartTime;
        private string _setStartedAt = "";
        private string _evaluatorId = "";
        private WidthReference _width; // この回の「幅の固定のしかた」（開始時の設定）
        private readonly List<ScoreEntry> _scores = new List<ScoreEntry>(); // この回の採点

        private EvaluationSet CurrentSet => _sets[_setIndex];
        private PlannedTrial CurrentTrial => CurrentSet.Trials[_trialIndex];

        public override string NotReadyReason
        {
            get
            {
                string reason = base.NotReadyReason;
                if (reason != "") return reason;
                return flow.config.IsValid(out string message) ? "" : $"設定に問題があります：{message}";
            }
        }

        // =================================================================
        // 開始・終了
        // =================================================================

        public override void Begin()
        {
            base.Begin();

            ExperimentConfig config = flow.config;
            _evaluatorId = flow.participantId;
            _width = config.widthReference;
            _scores.Clear();

            // ① 順番を作る（最初に基準、その後に候補）
            var random = new System.Random(ExperimentPlan.StableHash(_evaluatorId) * 17);
            _sets = new List<EvaluationSet>
            {
                new EvaluationSet
                {
                    IsBaseline = true,
                    Trials = CandidateEvaluationPlan.BuildTrials(config, 0,
                        new ConditionSpec(ViewingCondition.NoControl), random),
                },
            };
            foreach (CandidateItem item in CandidateEvaluationPlan.BuildOrder(
                         _evaluatorId, Candidates, config.candidateRounds))
            {
                List<PlannedTrial> trials = CandidateEvaluationPlan.BuildTrials(config, item.Order,
                    CandidateCondition(item.Influence), random);
                foreach (PlannedTrial trial in trials) SetupCandidateTrial(trial, item.Influence);
                _sets.Add(new EvaluationSet { Item = item, Trials = trials });
            }

            // ② 採点の CSV を新しく作る（体験だけのときは作らない）
            ScoreFilePath = "";
            if (flow.logger.RecordingEnabled)
            {
                Directory.CreateDirectory(flow.logger.OutputDirectory);
                string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                ScoreFilePath = Path.Combine(flow.logger.OutputDirectory,
                    $"{ScoreFilePrefix}{SanitizeId(_evaluatorId)}_{timestamp}.csv");
                File.WriteAllText(ScoreFilePath, ScoreHeader + "\n", new UTF8Encoding(true));
            }

            _setIndex = 0;
            _trialIndex = 0;
            EnterWaiting("");
        }

        public override void End()
        {
            flow.logger.EndFrameLogOnly();
            CurrentPhase = Phase.Finished;
            base.End();
        }

        // =================================================================
        // 毎フレームの処理
        // =================================================================

        protected void Update() // 継承した L の比較モードでも呼ばれるように protected
        {
            if (!IsActive) return;
            Keyboard keyboard = Keyboard.current;

            switch (CurrentPhase)
            {
                case Phase.Waiting:
                    if (keyboard != null && keyboard.spaceKey.wasPressedThisFrame) StartTrial();
                    break;
                case Phase.Running:
                    if (keyboard != null && keyboard.spaceKey.wasPressedThisFrame) EndTrial();
                    break;
                case Phase.Scoring:
                    UpdateScoring();
                    break;
            }
        }

        protected void LateUpdate()
        {
            if (!IsActive || CurrentPhase != Phase.Running) return;

            _trialTime += Time.deltaTime;
            string gazed = flow.MeasureGaze(_trialTime);
            flow.logger.LogFrame(_trialTime, gazed);

            if (flow.config.trialDurationSeconds > 0f && _trialTime >= flow.config.trialDurationSeconds)
            {
                EndTrial();
            }
        }

        // =================================================================
        // 試行
        // =================================================================

        /// <summary>次の試行の開始を待つ状態にします。</summary>
        /// <param name="header">説明の前に付ける文章</param>
        private void EnterWaiting(string header)
        {
            CurrentPhase = Phase.Waiting;
            flow.ResetScene();
            flow.headDisplay.Hide();

            string title = CurrentSet.IsBaseline
                ? (ScoreInVr ? $"【基準の鑑賞】この見え方を {BaselineScore} 点とします" : "【基準の鑑賞】（質問はありません）")
                : $"【評価 {CurrentSet.Item.Order} / {_sets.Count - 1}】";

            flow.instructionPanel.Show(
                header +
                $"{title}\n試行 {_trialIndex + 1} / {CurrentSet.Trials.Count}\n" +
                ExperimentFlow.DescribeInstruction(CurrentTrial) +
                "\nこの表示が正面に見えるように体と顔を向けて、\n準備ができたら実験者に合図してください。");
        }

        /// <summary>試行を始めます（テストからも呼べるよう public にしています）。</summary>
        public void StartTrial()
        {
            if (!IsActive || CurrentPhase != Phase.Waiting) return;
            if (_trialIndex == 0)
            {
                _setStartedAt = Now();
            }

            flow.PrepareTrialScene(CurrentTrial);
            flow.logger.BeginTrial(_evaluatorId, CurrentTrial, FrameFilePrefix);
            flow.instructionPanel.Hide();
            _trialTime = 0f;
            CurrentPhase = Phase.Running;
        }

        /// <summary>試行を終えます（テストからも呼べるよう public にしています）。</summary>
        public void EndTrial()
        {
            if (!IsActive || CurrentPhase != Phase.Running) return;
            flow.logger.EndFrameLogOnly();

            _trialIndex++;
            if (_trialIndex < CurrentSet.Trials.Count)
            {
                EnterWaiting("");
                return;
            }

            if (CurrentSet.IsBaseline)
            {
                // 基準は質問せずに次へ（VR で採点するときは 5点として記録する）
                AppendScoreRow("0", "0", CandidateScores.BaselineLabel, ScoreInVr ? BaselineScore : (int?)null);
                NextSet(ScoreInVr
                    ? $"基準の鑑賞は終わりです。\nいまの見え方を {BaselineScore} 点とします。\n\n"
                    : "基準の鑑賞は終わりです。\n\n");
            }
            else
            {
                EnterScoring();
            }
        }

        // =================================================================
        // 採点
        // =================================================================

        private void EnterScoring()
        {
            CurrentPhase = Phase.Scoring;
            flow.ResetScene();
            flow.instructionPanel.Hide();
            _score = BaselineScore;
            _scoringStartTime = Time.unscaledTime;
            if (ScoreInVr)
            {
                ShowScore();
                return;
            }
            flow.headDisplay.Show("6回の鑑賞が終わりました。\n\nHMD を外して、質問に答えてください。");
        }

        private void ShowScore()
        {
            // 点数の目盛り（選んでいる点数を［］で囲む）
            string scale = string.Join(" ", Enumerable.Range(0, MaxScore + 1)
                .Select(i => i == _score ? $"[{i}]" : $" {i} "));

            flow.headDisplay.Show(
                "【採点】いまの見え方の「見やすさ」は何点ですか？\n" +
                $"（制御なしの見え方が {BaselineScore} 点）\n\n" +
                $"{_score} 点\n{scale}\n\n" +
                "スティック左右で選んで、トリガーで決定");
        }

        private void UpdateScoring()
        {
            if (!ScoreInVr)
            {
                // 参加者がコントローラーに触れても進まないように、実験者の Enter キーだけで進む
                Keyboard keyboard = Keyboard.current;
                if (keyboard != null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame) &&
                    Time.unscaledTime - _scoringStartTime >= ConfirmDelay)
                {
                    ConfirmScore();
                }
                return;
            }

            ControllerInput input = flow.controllerInput;
            if (input.StickStep != 0)
            {
                SetScore(_score + input.StickStep);
            }
            if (input.ConfirmPressedThisFrame && Time.unscaledTime - _scoringStartTime >= ConfirmDelay)
            {
                ConfirmScore();
            }
        }

        /// <summary>点数を変えます（0〜10 に収めます）。</summary>
        public void SetScore(int value)
        {
            if (CurrentPhase != Phase.Scoring || !ScoreInVr) return;
            _score = Mathf.Clamp(value, 0, MaxScore);
            ShowScore();
        }

        /// <summary>回答を終えて次へ進みます（VR で採点するときは、いまの点数を保存します）。</summary>
        public void ConfirmScore()
        {
            if (CurrentPhase != Phase.Scoring) return;

            CandidateItem item = CurrentSet.Item;
            AppendScoreRow(item.Round.ToString(CultureInfo.InvariantCulture),
                item.Order.ToString(CultureInfo.InvariantCulture),
                CandidateText(item.Influence),
                ScoreInVr ? _score : (int?)null);
            if (ScoreInVr) _scores.Add(new ScoreEntry(item.Influence, _score, _width));

            flow.headDisplay.Hide();
            NextSet(ScoreInVr ? "採点を記録しました。\n\n" : "");
        }

        /// <summary>次のまとまりに進みます。全部終わったら終了の表示にします。</summary>
        private void NextSet(string header)
        {
            _setIndex++;
            _trialIndex = 0;
            if (_setIndex < _sets.Count)
            {
                EnterWaiting(header);
                return;
            }

            CurrentPhase = Phase.Finished;
            flow.ResetScene();
            flow.instructionPanel.Show("すべての評価が終了しました。\nご協力ありがとうございました。\n\nHMD を外してください。");
        }

        // =================================================================
        // 保存
        // =================================================================

        private void AppendScoreRow(string round, string order, string influence, int? score)
        {
            string line = string.Join(",", SanitizeId(_evaluatorId), round, order, influence,
                score?.ToString(CultureInfo.InvariantCulture) ?? "", _setStartedAt, Now(), _width.ToString()) +
                ExtraColumns;
            if (ScoreFilePath == "") return; // 体験だけ：記録しない
            File.AppendAllText(ScoreFilePath, line + "\n", new UTF8Encoding(false));
        }

        private static string Now()
        {
            return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        /// <summary>CSV やファイル名で困る文字（カンマや \ / : など）を「_」にします。</summary>
        private static string SanitizeId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return "Unknown";
            foreach (char c in Path.GetInvalidFileNameChars().Concat(new[] { ',' })) id = id.Replace(c, '_');
            return id.Trim();
        }

        // =================================================================
        // 実験者パネル
        // =================================================================

        public override void DrawPanel()
        {
            var small = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
            GUILayout.Label($"{ModeName}モード　評価者：{_evaluatorId}　" +
                            ExperimentPlan.DescribeWidthReference(_width));

            if (CurrentPhase == Phase.Finished)
            {
                GUILayout.Label("すべての評価が終了しました。");
            }
            else
            {
                string set = CurrentSet.IsBaseline
                    ? "基準（制御なし）"
                    : $"{CurrentSet.Item.Order} / {_sets.Count - 1}（{CurrentSet.Item.Round} 周目）　" +
                      DescribeCandidate(CurrentSet.Item.Influence);
                GUILayout.Label($"いまの評価：{set}");
                if (CurrentPhase == Phase.Waiting || CurrentPhase == Phase.Running)
                {
                    ExperimentFlow.DrawSpokenTarget(CurrentTrial);
                }

                switch (CurrentPhase)
                {
                    case Phase.Waiting:
                        GUILayout.Label($"試行 {_trialIndex + 1}/{CurrentSet.Trials.Count}　" +
                                        $"{ExperimentPlan.DescribePattern(CurrentTrial.Pattern)}　{ExperimentPlan.DescribeSide(CurrentTrial.Side)}");
                        GUILayout.Label("状態：待機中（被験者が正面を向いたら Space で開始）");
                        break;
                    case Phase.Running:
                        GUILayout.Label($"試行 {_trialIndex + 1}/{CurrentSet.Trials.Count}　{_trialTime:F1} 秒（Space で終了）");
                        break;
                    case Phase.Scoring:
                        if (ScoreInVr)
                        {
                            GUILayout.Label($"状態：採点中　{_score} 点（被験者がスティックとトリガーで入力。キーボードは ←→ と Enter）");
                        }
                        else
                        {
                            GUILayout.Label("状態：アンケート中。上の番号と候補の値の行に回答を入力して、終わったら Enter");
                        }
                        break;
                }
            }

            // いまの回の候補ごとの平均
            List<ScoreSummary> summaries = CandidateScores.Summarize(_scores);
            if (summaries.Count > 0)
            {
                GUILayout.Space(6);
                GUILayout.Label("この回の候補ごとの平均（回数）：", small);
                foreach (ScoreSummary s in summaries)
                {
                    GUILayout.Label($"　{DescribeCandidate(s.Influence)}：{s.Mean:F1} 点（{s.Count} 回）", small);
                }
            }
            GUILayout.Label(ScoreFilePath == "" ? "保存先：なし（体験のみ）" : $"保存先：{ScoreFilePath}", small);
        }
    }
}
