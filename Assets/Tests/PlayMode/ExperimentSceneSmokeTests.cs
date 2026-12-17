// =====================================================================
// ExperimentSceneSmokeTests.cs（自動テスト・PlayMode）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   実際に Experiment シーンを再生（Play）して、システム全体がつながって動くかを確かめるテストです。
//   「スモークテスト」とは「電源を入れて煙が出ないか（すぐ壊れないか）」を見る、という意味の
//   簡単な動作確認のことです。
//
// 【確認していること】
//   ・シーンを開いてエラーなく動く（参照の設定し忘れなどが無い）
//   ・頭を右に 25° 向けたとき、カメラが条件どおりの向き（v）になる
//       通常のVR視聴 → 25°、制御一定 → 約 32.42°、動的制御（止まっている） → 25°
//   ・見どころと反対側（左）を向いたときは、どの条件でも制御されない
//   ・影響度候補値評価モードで、採点が保存される
//   ・見回し方3パターンの計測モードで、記録と集計ができる
//   ・試行を開始して終了すると CSV ファイルが保存され、パターンに応じてオブジェクトが表示される
//   ・カメラ挙動チェックの自動再生で頭が動く
//   ・スロー再生でも、角速度 ω は本来の速さで計算される
//   ・一時停止中は ω・s・v が保たれる（視界が勝手に動かない）
//
// 【実行方法】
//   Window → General → Test Runner → PlayMode タブ → Run All
//   （先にメニュー「DynamicHighlights → 実験シーンを作成」でシーンを作っておく必要があります）
//
// 【[UnityTest] と IEnumerator について】
//   PlayMode のテストは、何フレームか進めながら確認したいので、
//   「yield return null;」で1フレーム待つことができる IEnumerator（コルーチン）で書きます。
// =====================================================================

using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace DynamicHighlights.Tests
{
    public class ExperimentSceneSmokeTests
    {
        private const string TestFolder = "ExperimentData/_smoke_test";

        private ExperimentFlow _flow;
        private GazeDirectionController _controller;
        private HeadPoseSource _headPose;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            // HMD が無い環境では XR の初期化でエラーのログが出ることがあるので、テストの失敗扱いにしない
            LogAssert.ignoreFailingMessages = true;

            SceneManager.LoadScene("Experiment");
            yield return null; // シーンの読み込みを待つ
            yield return null;

            _flow = Object.FindAnyObjectByType<ExperimentFlow>();
            _controller = Object.FindAnyObjectByType<GazeDirectionController>();
            _headPose = Object.FindAnyObjectByType<HeadPoseSource>();
            Assert.IsNotNull(_flow, "ExperimentFlow がシーンにありません");
            Assert.IsNotNull(_controller, "GazeDirectionController がシーンにありません");
            Assert.IsNotNull(_headPose, "HeadPoseSource がシーンにありません");
            Assert.IsNotNull(_controller.config, "設定ファイルが設定されていません");
        }

        [UnityTest]
        public IEnumerator 条件ごとにカメラが正しい向きになる()
        {
            // 正面を向いた状態でリセンター
            _headPose.SetSimulatedRotation(0f);
            _controller.Recenter();
            yield return null;

            // 元研究の最終的な値で確認する（設定ファイルの値は変えずに、テストの中だけで上書き）
            ExperimentConfig config = Object.Instantiate(_controller.config);
            config.highlightDirection = 45f;
            config.highlightWidth = 20f;
            config.referenceSlope = 0.55f;
            config.standardOmega = 60f;
            config.bezierLength = 5f;
            _controller.config = config;

            // ① 通常のVR視聴：v = r = 25°
            _controller.SetCondition(ViewingCondition.NoControl);
            yield return TurnTo(25f);
            Assert.AreEqual(25f, _controller.VirtualYaw, 0.1f);
            Assert.AreEqual(25f, CameraYaw(), 0.1f, "カメラの向き");

            // ② 制御一定（元研究、s = 0.55、L = 5）：r = 25° → v ≒ 32.42°
            //    （r = 25° は折れ点 P₁ の近くなので、ベジェ曲線の上の値になる）
            _controller.SetCondition(ViewingCondition.FixedControl);
            yield return Wait(3);
            Assert.AreEqual(32.42f, _controller.VirtualYaw, 0.1f);
            Assert.AreEqual(32.42f, CameraYaw(), 0.1f, "カメラの向き");

            // ③ 動的制御（k = 0.015）：止まっていれば ω = 0 → s = 1 → v = r = 25°
            _controller.InfluenceOverride = 0.015f;
            _controller.SetCondition(ViewingCondition.DynamicControl);
            yield return Wait(10);
            Assert.AreEqual(1f, _controller.Slope, 0.01f);
            Assert.AreEqual(25f, _controller.VirtualYaw, 0.1f);
            _controller.InfluenceOverride = null;

            // ④ 見どころと反対側（左 30°）は、制御一定でも制御されない（見どころは右の1か所だけ）
            _controller.SetCondition(ViewingCondition.FixedControl);
            yield return TurnTo(-30f);
            Assert.AreEqual(-30f, _controller.VirtualYaw, 0.1f);

            Object.Destroy(config);
        }

        [UnityTest]
        public IEnumerator ωのフィルタをオンにするとsに使うωだけがならされる()
        {
            _headPose.SetSimulatedRotation(0f);
            _controller.Recenter();
            yield return null;
            _controller.SetCondition(ViewingCondition.DynamicControl);

            _controller.OmegaFilterOverride = false;
            yield return TurnTo(10f);
            Assert.AreEqual(_controller.Omega, _controller.ControlOmega, "オフなら同じ");

            _controller.OmegaFilterOverride = true;
            _headPose.SetSimulatedRotation(0f);
            _controller.Recenter();
            yield return Wait(10);
            // 回し始めの1フレーム：直前の出力は 0 なので、フィルタをかけた値は 0 と ω の間になる
            // （何フレームも後で比べると、フレーム時間のばらつきで大小が入れ替わることがある）
            _headPose.SetSimulatedRotation(2f);
            yield return null;
            Assert.Greater(_controller.Omega, 0f);
            Assert.Greater(_controller.ControlOmega, 0f);
            Assert.Less(_controller.ControlOmega, _controller.Omega);
            Assert.AreEqual(_flow.config.oneEuroMinCutoff, _controller.OmegaFilterMinCutoffInUse);
            _controller.OmegaFilterOverride = null;
        }

        [UnityTest]
        public IEnumerator 体験のみでは本番と同じ流れで何も保存されない()
        {
            _flow.logger.outputFolderName = TestFolder;
            string folder = _flow.logger.OutputDirectory;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            _flow.participantId = "P01";

            // 本番の流れ：練習から最後の試行まで
            _flow.BeginTrialRun();
            int trials = 0;
            while (_flow.CurrentState == ExperimentFlow.State.Ready)
            {
                _flow.StartTrial();
                if (trials % 10 == 0) yield return null;
                _flow.EndTrial();
                trials++;
            }
            Assert.AreEqual(ExperimentFlow.State.Finished, _flow.CurrentState);
            Assert.AreEqual(_flow.TrialCount, trials);
            Assert.IsFalse(Directory.Exists(folder), "本番の流れでフォルダもファイルも作らない");
            _flow.EndExperiment();
            Assert.IsFalse(_flow.IsTrialRun);

            // k の比較と L の比較：基準と候補1つ分
            foreach (CandidateEvaluationMode mode in new[] { _flow.candidateMode, _flow.rateLimitMode })
            {
                _flow.BeginTrialRun(mode);
                _controller.OmegaFilterOverride = true; // 体験中に O キーで入れた
                for (int set = 0; set < 2; set++)
                {
                    for (int i = 0; i < 6; i++)
                    {
                        mode.StartTrial();
                        yield return null;
                        mode.EndTrial();
                    }
                }
                Assert.AreEqual(CandidateEvaluationMode.Phase.Scoring, mode.CurrentPhase);
                mode.ConfirmScore();
                Assert.AreEqual("", mode.ScoreFilePath);
                Assert.IsFalse(Directory.Exists(folder), mode.ModeName + "で何も作らない");
                mode.End();
                Assert.IsFalse(_flow.IsTrialRun, "終了すると記録する状態に戻る");
                Assert.IsNull(_controller.OmegaFilterOverride, "体験で入れたフィルタは残らない");
            }

            // 体験の後の本番は、ふつうに記録される
            _flow.BeginExperiment();
            _flow.StartTrial();
            yield return null;
            _flow.EndTrial();
            Assert.IsNotEmpty(Directory.GetFiles(folder, "*_frames.csv"));
            Assert.IsNotEmpty(Directory.GetFiles(folder, "*_summary.csv"));
        }

        [UnityTest]
        public IEnumerator 固定の上限Lは本実験とkの比較の動的制御だけにかかる()
        {
            // 設定ファイルの値は変えずに、テストの中だけで上書きする
            ExperimentConfig config = Object.Instantiate(_flow.config);
            config.fixedRateLimit = 1.5f;
            _flow.config = config;
            _controller.config = config;
            _flow.participantId = "P01";

            // 本実験：動的制御の試行だけに L がかかる
            _flow.BeginTrialRun();
            int dynamicTrials = 0;
            while (_flow.CurrentState == ExperimentFlow.State.Ready)
            {
                PlannedTrial trial = _flow.CurrentTrial;
                _flow.StartTrial();
                bool dynamic = trial.Condition == ViewingCondition.DynamicControl;
                if (dynamic) dynamicTrials++;
                Assert.AreEqual(dynamic ? 1.5f : (float?)null, _controller.RateLimitOverride, trial.Condition.ToString());
                _flow.EndTrial();
            }
            Assert.Greater(dynamicTrials, 0);
            _flow.EndExperiment();

            // k の比較：基準（制御なし）にはかけず、候補にはかける
            CandidateEvaluationMode mode = _flow.candidateMode;
            _flow.BeginTrialRun(mode);
            for (int i = 0; i < 6; i++)
            {
                mode.StartTrial();
                Assert.IsNull(_controller.RateLimitOverride);
                mode.EndTrial();
            }
            mode.StartTrial();
            yield return null;
            Assert.AreEqual(1.5f, _controller.RateLimitOverride);
            mode.End();

            // L の比較：固定の L ではなく、比べる候補の値を使う
            _flow.BeginTrialRun(_flow.rateLimitMode);
            for (int i = 0; i < 6; i++)
            {
                _flow.rateLimitMode.StartTrial();
                _flow.rateLimitMode.EndTrial();
            }
            _flow.rateLimitMode.StartTrial();
            yield return null;
            CollectionAssert.Contains(config.candidateRateLimits, _controller.RateLimitOverride.Value);
            _flow.rateLimitMode.End();

            Object.Destroy(config);
        }

        [UnityTest]
        public IEnumerator 一試行を実行するとCSVが保存される()
        {
            // テスト用のフォルダに保存し、終わったら消す
            _flow.logger.outputFolderName = TestFolder;
            string folder = _flow.logger.OutputDirectory;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);

            _flow.participantId = "P99";
            _flow.BeginExperiment();
            Assert.AreEqual(ExperimentFlow.State.Ready, _flow.CurrentState);

            // 最初の試行は練習の「見どころの鑑賞」（右）：見どころだけが表示され、φ がその試行の値になる
            PlannedTrial first = _flow.CurrentTrial;
            Assert.IsTrue(first.IsPractice);
            Assert.AreEqual(ViewingPattern.Highlight, first.Pattern);

            _flow.StartTrial();
            Assert.AreEqual(ExperimentFlow.State.Running, _flow.CurrentState);
            Assert.AreEqual(first.HighlightYaw, _controller.CurrentPhi, 1e-4f, "見どころの方向が試行の値になる");
            Assert.AreEqual(1, _flow.targets.Count(t => t.IsVisible), "見どころの鑑賞では見どころだけを表示");
            yield return Wait(10);

            string framesFile = _flow.logger.LastFramesFilePath;
            _flow.EndTrial();
            Assert.AreEqual(ExperimentFlow.State.Ready, _flow.CurrentState, "次の試行の待機に戻る");

            Assert.IsTrue(File.Exists(framesFile), "フレームログが保存されている");
            StringAssert.Contains("influence_k", File.ReadAllLines(framesFile)[0], "影響度の列がある");
            StringAssert.Contains("width_reference", File.ReadAllLines(framesFile)[0], "幅の固定の列がある");
            Assert.Greater(File.ReadAllLines(framesFile).Length, 5, "フレームログに行がある");

            string summary = Path.Combine(folder, "P99_summary.csv");
            Assert.IsTrue(File.Exists(summary), "まとめファイルが保存されている");
            string[] lines = File.ReadAllLines(summary);
            Assert.AreEqual(2, lines.Length, "ヘッダー + 表示していたオブジェクト（見どころ）の1行");
            StringAssert.Contains("pattern", lines[0], "パターンの列がある");
            StringAssert.Contains("influence_k", lines[0], "影響度の列がある");
            StringAssert.Contains("width_reference", lines[0], "幅の固定の列がある");
            Assert.IsFalse(lines[0].Contains("label"), "読み上げの列は無い");
            StringAssert.Contains(",Highlight,1,", lines[1], "見どころの行で、見てもらう対象（is_intended = 1）になっている");

            // 次の試行（練習の「手前の鑑賞」、左）では見どころと青い箱の2つが表示される
            PlannedTrial second = _flow.CurrentTrial;
            Assert.AreEqual(ViewingPattern.BeforeHighlight, second.Pattern);
            _flow.StartTrial();
            Assert.AreEqual(2, _flow.targets.Count(t => t.IsVisible), "見どころと青い箱を表示");
            yield return Wait(3);
            _flow.EndTrial();
            Assert.AreEqual(1 + 1 + 2, File.ReadAllLines(summary).Length, "2試行目の2行が追記される");

            Directory.Delete(folder, true);
        }

        [UnityTest]
        public IEnumerator 影響度候補値評価モードで採点が保存される()
        {
            bool scoreInVr = _flow.config.candidateScoreInVr;
            _flow.config.candidateScoreInVr = true; // VR 内で採点する設定で確かめる
            _flow.logger.outputFolderName = TestFolder;
            string folder = _flow.logger.OutputDirectory;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);

            CandidateEvaluationMode mode = _flow.candidateMode;
            Assert.IsNotNull(mode, "評価モードがシーンにありません（シーンを作り直してください）");
            _flow.participantId = "E01";
            mode.Begin();

            // 基準（制御なし）の6試行 → 5点として保存される
            for (int i = 0; i < 6; i++)
            {
                mode.StartTrial();
                Assert.AreEqual(ViewingCondition.NoControl, _controller.condition, "基準は制御なし");
                yield return Wait(2);
                mode.EndTrial();
            }

            // 最初の候補の6試行 → 採点画面になる
            for (int i = 0; i < 6; i++)
            {
                mode.StartTrial();
                Assert.AreEqual(ViewingCondition.DynamicControl, _controller.condition, "候補は動的制御");
                yield return Wait(2);
                mode.EndTrial();
            }
            Assert.AreEqual(CandidateEvaluationMode.Phase.Scoring, mode.CurrentPhase);
            mode.SetScore(8);
            mode.ConfirmScore();

            string[] lines = File.ReadAllLines(mode.ScoreFilePath);
            Assert.AreEqual(3, lines.Length, "見出し + 基準 + 1候補");
            StringAssert.Contains(",none,5,", lines[1]);
            StringAssert.Contains(",8,", lines[2]);

            mode.End();
            Assert.IsFalse(mode.IsActive);
            Directory.Delete(folder, true);
            _flow.config.candidateScoreInVr = scoreInVr;
        }

        [UnityTest]
        public IEnumerator 影響度候補値評価モードで採点しないときは順番だけが保存される()
        {
            bool scoreInVr = _flow.config.candidateScoreInVr;
            _flow.config.candidateScoreInVr = false;
            _flow.logger.outputFolderName = TestFolder;
            string folder = _flow.logger.OutputDirectory;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);

            CandidateEvaluationMode mode = _flow.candidateMode;
            _flow.participantId = "E01";
            mode.Begin();
            for (int i = 0; i < 12; i++) // 基準の6試行 + 最初の候補の6試行
            {
                mode.StartTrial();
                yield return Wait(2);
                mode.EndTrial();
            }
            Assert.AreEqual(CandidateEvaluationMode.Phase.Scoring, mode.CurrentPhase, "回答を待つ");
            mode.ConfirmScore();

            string[] lines = File.ReadAllLines(mode.ScoreFilePath);
            Assert.AreEqual(3, lines.Length, "見出し + 基準 + 1候補");
            Assert.AreEqual("", lines[2].Split(',')[4], "点数は空欄");
            Assert.AreEqual("1", lines[2].Split(',')[2], "何番目かは記録される");

            mode.End();
            Directory.Delete(folder, true);
            _flow.config.candidateScoreInVr = scoreInVr;
        }

        [UnityTest]
        public IEnumerator 線形の上限Lの候補値評価モードで試行にLがかかる()
        {
            _flow.logger.outputFolderName = TestFolder;
            string folder = _flow.logger.OutputDirectory;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);

            RateLimitEvaluationMode mode = _flow.rateLimitMode;
            Assert.IsNotNull(mode, "実行時に追加される");
            _flow.participantId = "E01";
            mode.Begin();

            for (int i = 0; i < 6; i++) // 基準（制御なし）
            {
                mode.StartTrial();
                Assert.IsNull(_controller.RateLimitOverride, "基準には L が無い");
                yield return Wait(2);
                mode.EndTrial();
            }

            mode.StartTrial();
            Assert.AreEqual(ViewingCondition.DynamicControl, _controller.condition);
            Assert.AreEqual(_flow.config.rateLimitInfluence, _controller.CurrentInfluence, 1e-6f, "k は固定");
            Assert.IsNotNull(_controller.RateLimitOverride);
            CollectionAssert.Contains(_flow.config.candidateRateLimits, _controller.RateLimitOverride.Value);
            yield return Wait(2);
            mode.EndTrial();

            StringAssert.Contains("slope_rate_limit", File.ReadAllLines(mode.ScoreFilePath)[0]);
            mode.End();
            Assert.IsNull(_controller.RateLimitOverride, "終わったら解除する");
            Directory.Delete(folder, true);
        }

        [UnityTest]
        public IEnumerator 見回しの計測モードで記録と集計ができる()
        {
            _flow.logger.outputFolderName = TestFolder;
            string folder = _flow.logger.OutputDirectory;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            float seconds = _flow.config.lookAroundSeconds;
            int trials = _flow.config.lookAroundTrialsPerPattern;
            _flow.config.lookAroundSeconds = 0.6f;
            _flow.config.lookAroundTrialsPerPattern = 1;

            LookAroundMeasurementMode mode = _flow.lookAroundMode;
            Assert.IsNotNull(mode, "実行時に追加される");
            mode.countdownSeconds = 0.1f;
            _flow.participantId = "E01";
            mode.Begin();

            for (int i = 0; i < 3; i++)
            {
                mode.StartTrial();
                float start = Time.realtimeSinceStartup;
                while (mode.CurrentPhase != LookAroundMeasurementMode.Phase.Recording) yield return null;
                Assert.AreEqual(ViewingCondition.NoControl, _controller.condition, "制御はかけない");
                Assert.AreEqual(2, _flow.targets.Count(t => t.IsVisible), "円柱と青い箱を置く");
                float yaw = 0f;
                while (mode.CurrentPhase == LookAroundMeasurementMode.Phase.Recording)
                {
                    yaw += 40f * Time.deltaTime;
                    _headPose.SetSimulatedRotation(yaw);
                    Assert.Less(Time.realtimeSinceStartup - start, 10f, "終わらない");
                    yield return null;
                }
            }
            Assert.AreEqual(LookAroundMeasurementMode.Phase.Finished, mode.CurrentPhase);
            Assert.AreEqual(0, _flow.targets.Count(t => t.IsVisible), "終わったら隠す");

            string raw = Path.Combine(mode.OutputFolder, "raw");
            Assert.AreEqual(3, Directory.GetFiles(raw, "*_frames.csv").Length);
            Assert.AreEqual(1 + 3 * 3, File.ReadAllLines(Path.Combine(mode.OutputFolder, "summary_trials.csv")).Length);
            string[] row = File.ReadAllLines(Directory.GetFiles(raw, "*_free_*_frames.csv")[0])[2].Split(',');
            Assert.AreEqual(Core.LookAroundAnalysis.RawHeader.Split(',').Length, row.Length, "列の数が見出しと同じ");

            // 取り直すと、記録が excluded に移って、その回の待機に戻る
            mode.RedoLast();
            Assert.AreEqual(LookAroundMeasurementMode.Phase.Waiting, mode.CurrentPhase);
            Assert.AreEqual(2, Directory.GetFiles(raw, "*_frames.csv").Length);
            Assert.AreEqual(1, Directory.GetFiles(Path.Combine(raw, "excluded")).Length);

            // 始め直すと、残っている回は飛ばして続きから
            mode.End();
            mode.Begin();
            Assert.AreEqual(3, mode.CurrentTrial.Value.Order);
            mode.End();

            Directory.Delete(folder, true);
            _flow.config.lookAroundSeconds = seconds;
            _flow.config.lookAroundTrialsPerPattern = trials;
        }

        [UnityTest]
        public IEnumerator 自動再生のパターンで頭が動く()
        {
            CameraCheckDriver driver = GetOrAddDriver();

            // 「速く回して急停止」：φ−20°（初期値なら 25°）まで 150°/秒で回して 2 秒止まる
            float phi = _controller.config.Phi;
            CameraCheckDriver.MotionPattern pattern = CameraCheckDriver.CreatePatterns(phi)[2];
            _controller.SetCondition(ViewingCondition.FixedControl);
            Assert.IsTrue(driver.Play(pattern), "HMD が無いので再生できるはず");

            yield return new WaitForSeconds(0.8f); // 回し終わって止まっている途中
            Assert.IsTrue(driver.IsPlaying);
            Assert.AreEqual(phi - 20f, _controller.RealYaw, 0.5f, "頭の向き r がパターンの角度になっている");
            float expected = Core.HighlightMapping.MapAbsolute(phi - 20f, phi, _controller.config.W,
                _controller.config.SRef, _controller.config.L);
            Assert.AreEqual(expected, _controller.VirtualYaw, 0.5f, "制御一定なので v は制御関数どおり");

            var history = new System.Collections.Generic.List<CameraCheckDriver.Sample>();
            driver.CopyHistory(history);
            Assert.Greater(history.Count, 1, "履歴が記録されている");

            driver.Stop();
            Assert.IsFalse(driver.IsPlaying);
        }

        [UnityTest]
        public IEnumerator スロー再生でも角速度は本来の速さで計算される()
        {
            CameraCheckDriver driver = GetOrAddDriver();
            ExperimentConfig config = _controller.config;

            // 「速く往復」（150°/秒）を 0.25 倍のスローで再生する
            CameraCheckDriver.MotionPattern pattern = CameraCheckDriver.CreatePatterns(config.Phi)[1];
            _controller.InfluenceOverride = 0.015f;
            _controller.SetCondition(ViewingCondition.DynamicControl);
            Assert.IsTrue(driver.Play(pattern));
            Assert.IsTrue(driver.SetPlaybackSpeed(0.25f));
            Assert.AreEqual(0.25f, Time.timeScale, 1e-4f);

            float realStart = Time.realtimeSinceStartup;      // 現実の時間
            yield return new WaitForSeconds(0.3f);            // ゲーム内時間で 0.3 秒（回している途中）
            float realElapsed = Time.realtimeSinceStartup - realStart;

            Assert.Greater(realElapsed, 0.9f, "現実の時間では約 4 倍（1.2 秒）かかる＝映像はスロー");
            Assert.AreEqual(150f, _controller.Omega, 10f, "ω は本来の速さ（150°/秒）で計算される");
            Assert.AreEqual(config.SRef, _controller.Slope, 0.001f, "ω が ω_std より速いので、先行研究と同じ s_ref");

            driver.ResetTime();
            Assert.AreEqual(1f, Time.timeScale, 1e-4f, "元に戻すと等速");
            driver.Stop();
            _controller.InfluenceOverride = null;
        }

        [UnityTest]
        public IEnumerator 一時停止中はωとsとvが保たれる()
        {
            CameraCheckDriver driver = GetOrAddDriver();
            ExperimentConfig config = _controller.config;

            // 動的制御で「速く往復」（150°/秒）を再生し、回している途中で一時停止する
            _controller.SetCondition(ViewingCondition.DynamicControl);
            Assert.IsTrue(driver.Play(CameraCheckDriver.CreatePatterns(config.Phi)[1]));
            yield return new WaitForSeconds(0.2f); // r ≈ 30°（見どころの手前を速く回している途中）
            Assert.IsTrue(driver.SetPaused(true));
            yield return null; // 一時停止が反映されるのを待つ

            float omega = _controller.Omega;
            float slope = _controller.Slope;
            float v = _controller.VirtualYaw;
            Assert.Greater(omega, 100f, "止める前は速く回している");

            // 一時停止のまま 20 フレーム待っても、値が変わらない
            yield return Wait(20);
            Assert.AreEqual(omega, _controller.Omega, 1e-3f, "ω は止めた瞬間の値のまま（0 にならない）");
            Assert.AreEqual(slope, _controller.Slope, 1e-4f, "s も止めた瞬間の値のまま");
            Assert.AreEqual(v, _controller.VirtualYaw, 1e-3f, "一時停止中は視界も動かない");

            // 一時停止中に条件を切り替えても、ω は保たれる
            _controller.SetCondition(ViewingCondition.NoControl);
            yield return null;
            Assert.AreEqual(omega, _controller.Omega, 1e-3f, "条件を変えても ω は保たれる");
            Assert.AreEqual(1f, _controller.Slope, 1e-4f, "通常の視聴なので s = 1");

            driver.ResetTime();
            driver.Stop();
        }

        /// <summary>テストの後は、必ず時間の進み方を等速に戻す（他のテストに影響しないように）。</summary>
        [TearDown]
        public void TearDown()
        {
            Time.timeScale = 1f;
        }

        // ---- 補助関数 ----

        /// <summary>
        /// シーンの CameraCheckDriver を返します。無ければこのテストの間だけ追加します
        /// （カメラ挙動チェックのウィンドウと同じ動き）。
        /// </summary>
        private CameraCheckDriver GetOrAddDriver()
        {
            var driver = Object.FindAnyObjectByType<CameraCheckDriver>();
            if (driver == null)
            {
                driver = _controller.gameObject.AddComponent<CameraCheckDriver>();
                driver.controller = _controller;
                driver.headPose = _headPose;
                driver.config = _controller.config;
            }
            return driver;
        }

        /// <summary>模擬操作の頭の向きを、少しずつ目的の角度まで回します。</summary>
        private IEnumerator TurnTo(float yaw)
        {
            for (int i = 1; i <= 10; i++)
            {
                _headPose.SetSimulatedRotation(yaw * i / 10f);
                yield return null;
            }
            yield return Wait(3);
        }

        private static IEnumerator Wait(int frames)
        {
            for (int i = 0; i < frames; i++) yield return null;
        }

        /// <summary>カメラのヨー角（左右の向き）[度]</summary>
        private float CameraYaw()
        {
            Vector3 forward = _controller.viewCamera.forward;
            return Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        }
    }
}
