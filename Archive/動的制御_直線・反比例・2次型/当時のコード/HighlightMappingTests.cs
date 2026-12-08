// =====================================================================
// HighlightMappingTests.cs（自動テスト）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   HighlightMapping.cs の数式（元研究の論文 2.2〜2.3節、動的制御の s(ω)）が正しく実装されているかを、
//   自動でチェックする「テスト」です。
//
// 【テストとは】
//   「この値を入れたら、この値が返ってくるはず」という確認をプログラムで書いておくものです。
//   数式を書き換えたときにテストを実行すれば、うっかり壊していないかすぐに分かります。
//   Unity では Window → General → Test Runner を開き、EditMode タブの「Run All」で実行できます。
//
// 【書き方】
//   [Test] を付けた関数が1つのテストです。
//   Assert.AreEqual(期待する値, 実際の値, 許す誤差) で「同じになっているか」を確認します。
//   ずれていたらテストは失敗（赤）、合っていれば成功（緑）になります。
//
// 【ここで使う値】
//   元研究の論文で最終的に使われた φ = 45°, w = 20°, s = 0.55, L = 5 を基本にします。
//   動的制御のテストは、標準角速度 60°/秒・傾きの下限 0.4 を使います。
//   （角のある折れ線の確認だけは、スライド8と同じ s = 0.5 も使います）
//
// 【元研究のコードと比べた値について】
//   「元研究のコードと同じ値になる」テストの期待値は、元研究の RotationController.cs
//   （Assets/360-Image/Scripts/）の計算をそのまま実行して求めた値です。
// =====================================================================

using DynamicHighlights.Core;
using NUnit.Framework;

namespace DynamicHighlights.Tests
{
    public class HighlightMappingTests
    {
        private const float Phi = 45f;
        private const float W = 20f;
        private const float S0 = 0.55f;   // 元研究の最適値
        private const float L = 5f;       // 元研究のベジェ曲線の長さ
        private const float OmegaStd = 60f; // 標準角速度（テスト用の値）
        private const float SMin = 0.4f;    // 傾きの下限
        private const float Tolerance = 1e-3f; // 許す誤差

        // ---------------- 論文の式 2.1〜2.5：端点 ----------------

        [Test]
        public void 端点が論文の式どおりに計算される()
        {
            MappingEndpoints e = HighlightMapping.ComputeEndpoints(Phi, W, S0);
            Assert.AreEqual(35f, e.V1, Tolerance, "v₁ = φ − w/2 = 35");
            Assert.AreEqual(55f, e.V2, Tolerance, "v₂ = φ + w/2 = 55");
            Assert.AreEqual(45f - 10f / 0.55f, e.R1, Tolerance, "r₁ = φ − w/(2s) ≒ 26.82");
            Assert.AreEqual(45f + 10f / 0.55f, e.R2, Tolerance, "r₂ = φ + w/(2s) ≒ 63.18");
        }

        [Test]
        public void 見どころが左でも端点の式はそのまま使える()
        {
            MappingEndpoints e = HighlightMapping.ComputeEndpoints(-Phi, W, 0.5f);
            Assert.AreEqual(-55f, e.V1, Tolerance);
            Assert.AreEqual(-35f, e.V2, Tolerance);
            Assert.AreEqual(-65f, e.R1, Tolerance);
            Assert.AreEqual(-25f, e.R2, Tolerance);
        }

        // ---------------- 論文 2.2節：角のある折れ線（L = 0） ----------------

        [Test]
        public void 折れ線がr1とr2と90度でつながっている()
        {
            MappingEndpoints e = HighlightMapping.ComputeEndpoints(Phi, W, S0);
            const float d = 1e-3f;

            // 境目のすぐ左とすぐ右で、v がほぼ同じ値になる（＝線が途切れていない）
            Assert.AreEqual(e.V1, Polyline(e.R1 - d), 0.01f);
            Assert.AreEqual(e.V1, Polyline(e.R1 + d), 0.01f);
            Assert.AreEqual(e.V2, Polyline(e.R2 - d), 0.01f);
            Assert.AreEqual(e.V2, Polyline(e.R2 + d), 0.01f);
            Assert.AreEqual(90f, Polyline(90f), Tolerance);
            Assert.AreEqual(0f, Polyline(0f), Tolerance);
        }

        [Test]
        public void スライド8の図と同じ点を通る()
        {
            // |ω| ≧ 90 のグラフ（s = 0.5）：P₁ = (25, 35)、P₂ = (65, 55)
            Assert.AreEqual(35f, HighlightMapping.MapAbsolute(25f, Phi, W, 0.5f, 0f), Tolerance);
            Assert.AreEqual(55f, HighlightMapping.MapAbsolute(65f, Phi, W, 0.5f, 0f), Tolerance);
            // 見どころ範囲内では傾き 0.5：r = 35 → v = 0.5 × (35 − 45) + 45 = 40
            Assert.AreEqual(40f, HighlightMapping.MapAbsolute(35f, Phi, W, 0.5f, 0f), Tolerance);
        }

        // ---------------- 論文 2.3節：ベジェ曲線で滑らかにした関数 ----------------

        [Test]
        public void 見どころ方向では実視線と仮想視線が一致する()
        {
            Assert.AreEqual(Phi, Map(Phi), Tolerance);
        }

        [Test]
        public void 折れ点から離れた所では折れ線と同じ値になる()
        {
            // ベジェ曲線で置き換えるのは折れ点の近く（L = 5 の範囲）だけ
            foreach (float r in new[] { 5f, 10f, 20f, 35f, 45f, 55f, 70f, 80f })
            {
                Assert.AreEqual(Polyline(r), Map(r), Tolerance, $"r = {r}");
            }
        }

        [Test]
        public void 折れ点の近くは折れ線より内側を通る()
        {
            MappingEndpoints e = HighlightMapping.ComputeEndpoints(Phi, W, S0);
            // P₁ は上に凸の角なので、曲線は折れ線より下を通る。P₂ は下に凸なので上を通る。
            Assert.Less(Map(e.R1), e.V1 - 0.5f, "P₁ の角が丸められている");
            Assert.Greater(Map(e.R2), e.V2 + 0.5f, "P₂ の角が丸められている");
        }

        [Test]
        public void 元研究のコードと同じ値になる()
        {
            // 元研究の RotationController.cs（bezier モード、t=45, w=20, s=0.55, L=5）の計算結果。
            // 元研究のコードは曲線を50点の折れ線で近似しているので、0.001° 程度の差は許す。
            Assert.AreEqual(32.4208f, Map(25f), 2e-3f);
            Assert.AreEqual(34.1493f, Map(26.82f), 2e-3f);
            Assert.AreEqual(36.6603f, Map(30f), 2e-3f);
            Assert.AreEqual(53.3397f, Map(60f), 2e-3f);
            Assert.AreEqual(55.8508f, Map(63.18f), 2e-3f);
        }

        [Test]
        public void 傾きがなめらかに変わる()
        {
            // 隣り合う小さな区間の傾きを比べ、急に変わる所（角）が無いことを確かめる。
            // （r = 0 は見どころと反対側との境目で、元研究どおり角が残るので除く）
            const float h = 0.01f;
            float previousSlope = (Map(1f) - Map(1f - h)) / h;
            for (float r = 1f + h; r <= 90f; r += h)
            {
                float slope = (Map(r) - Map(r - h)) / h;
                Assert.AreEqual(previousSlope, slope, 0.02f, $"r = {r}");
                previousSlope = slope;
            }
        }

        [Test]
        public void 制御関数は単調に増加する()
        {
            // r が増えれば v も必ず増える（視界が逆戻りしない）
            float previous = Map(-90f);
            for (float r = -89.5f; r <= 90f; r += 0.5f)
            {
                float v = Map(r);
                Assert.Greater(v, previous, $"r = {r}");
                previous = v;
            }
        }

        [Test]
        public void 傾きが1なら制御なしと同じになる()
        {
            for (float r = -180f; r <= 180f; r += 2.5f)
            {
                Assert.AreEqual(r, HighlightMapping.MapAbsolute(r, Phi, W, 1f, L), Tolerance, $"r = {r}");
            }
        }

        // ---------------- 見どころは1か所（片側だけ制御） ----------------

        [Test]
        public void 見どころと反対側は制御なし()
        {
            for (float r = -90f; r <= 0f; r += 5f)
            {
                Assert.AreEqual(r, Map(r), Tolerance, $"r = {r}");
            }
            Assert.AreEqual(0f, Map(0f), Tolerance, "正面を向いたら v = 0（元研究のコードでは 0.31° ずれていた）");
        }

        [Test]
        public void 見どころが左なら左右反転した形になる()
        {
            for (float r = -90f; r <= 90f; r += 2.5f)
            {
                float right = HighlightMapping.MapAbsolute(r, Phi, W, S0, L);
                float left = HighlightMapping.MapAbsolute(-r, -Phi, W, S0, L);
                Assert.AreEqual(-right, left, Tolerance, $"r = {r}");
            }
        }

        [Test]
        public void 九十度より外側は制御なし()
        {
            // 元研究のコード（bezier モード）ではここが NaN になっていた
            Assert.AreEqual(100f, Map(100f), Tolerance);
            Assert.AreEqual(150f, Map(150f), Tolerance);
            Assert.AreEqual(-150f, Map(-150f), Tolerance);
        }

        // ---------------- 動的制御：s(ω) ----------------

        [Test]
        public void 影響度が0ならどの角速度でも先行研究と同じ()
        {
            foreach (float omega in new[] { 0f, 30f, 60f, 120f, 300f })
            {
                Assert.AreEqual(S0, Slope(omega, 0f), Tolerance, $"ω = {omega}");
            }
        }

        [Test]
        public void 標準角速度なら影響度によらず先行研究と同じ()
        {
            foreach (float k in new[] { 0f, 0.5f, 1f, 2f })
            {
                Assert.AreEqual(S0, Slope(OmegaStd, k), Tolerance, $"k = {k}");
            }
        }

        [Test]
        public void ゆっくりなら制御が弱く速ければ強くなる()
        {
            // k = 0.5：ω = 0 → 0.55 + 0.5 × 0.45 = 0.775、ω = 90 → 0.55 − 0.5 × 0.45 × 0.5 = 0.4375
            Assert.AreEqual(0.775f, Slope(0f, 0.5f), Tolerance, "止まっていても k < 1 なら弱い制御が残る");
            Assert.AreEqual(0.4375f, Slope(90f, 0.5f), Tolerance);
            // k = 1：ω = 0 でちょうど制御なし（s = 1）
            Assert.AreEqual(1f, Slope(0f, 1f), Tolerance);
            // 影響度が大きいほど、基準からの変化が大きい
            Assert.Greater(Slope(30f, 1f), Slope(30f, 0.5f));
            Assert.Less(Slope(70f, 1f), Slope(70f, 0.5f));
        }

        [Test]
        public void 傾きは下限と1で頭打ちになる()
        {
            Assert.AreEqual(SMin, Slope(300f, 1f), Tolerance, "速すぎても s_min より小さくならない");
            Assert.AreEqual(1f, Slope(0f, 2f), Tolerance, "遅すぎても 1 を超えない");
        }

        [Test]
        public void 左回り負の角速度でも絶対値で計算する()
        {
            Assert.AreEqual(Slope(90f, 0.5f), Slope(-90f, 0.5f), Tolerance);
        }

        [Test]
        public void 制御強度cは先行研究を1とした強さになる()
        {
            Assert.AreEqual(0f, HighlightMapping.ControlStrength(1f, S0), Tolerance, "s=1 → c=0（制御なし）");
            Assert.AreEqual(1f, HighlightMapping.ControlStrength(S0, S0), Tolerance, "s=s_ref → c=1（元研究と同じ）");
            Assert.AreEqual(0.5f, HighlightMapping.ControlStrength(0.775f, S0), Tolerance);
            Assert.Greater(HighlightMapping.ControlStrength(SMin, S0), 1f, "元研究より強い制御は c > 1");
        }

        // ---------------- パラメータのチェック ----------------

        [Test]
        public void sの下限が正しく計算される()
        {
            // s > w / (2·min(|φ|, 90−|φ|)) = 20 / 90 = 0.222…
            Assert.AreEqual(20f / 90f, HighlightMapping.MinimumValidSlope(Phi, W), Tolerance);
            Assert.AreEqual(20f / 90f, HighlightMapping.MinimumValidSlope(-Phi, W), Tolerance, "左でも同じ");
        }

        [Test]
        public void 正しくないパラメータを見つけられる()
        {
            Assert.IsTrue(HighlightMapping.Validate(Phi, W, S0, L, out _), "元研究の値は正しい");
            Assert.IsTrue(HighlightMapping.Validate(-Phi, W, S0, L, out _), "見どころが左でもよい");
            Assert.IsTrue(HighlightMapping.Validate(Phi, W, S0, 0f, out _), "L = 0（角のある折れ線）でもよい");
            Assert.IsFalse(HighlightMapping.Validate(Phi, W, 0.2f, L, out _), "s₀ が下限より小さい");
            Assert.IsFalse(HighlightMapping.Validate(10f, W, S0, L, out _), "w/2 が φ 以上");
            Assert.IsFalse(HighlightMapping.Validate(95f, W, S0, L, out _), "φ が 90 以上");
            Assert.IsFalse(HighlightMapping.Validate(0f, W, S0, L, out _), "φ = 0 は不可");
            Assert.IsFalse(HighlightMapping.Validate(Phi, W, S0, 20f, out _), "L が大きすぎる");
            Assert.IsFalse(HighlightMapping.Validate(Phi, W, S0, -1f, out _), "L が負");
        }

        // ---------------- 既知の挙動（急停止） ----------------

        [Test]
        public void 止まったままsが戻るとvが動く_既知の挙動()
        {
            // 動的制御（k = 1）で r = 25° まで速く回すと s = s_min = 0.4 なので v = 37°。
            // そこで急に止まると ω = 0 → s = 1 に戻り v = 25° になる（頭は止まっているのに視界が 12° 戻る）。
            // 研究の焦点ではないため、実験前に被験者へ口頭で伝えて対応する挙動です。
            float vFast = HighlightMapping.MapAbsolute(25f, Phi, W, Slope(300f, 1f), L);
            float vStopped = HighlightMapping.MapAbsolute(25f, Phi, W, Slope(0f, 1f), L);
            Assert.AreEqual(12f, vFast - vStopped, 0.01f);
        }

        [Test]
        public void 影響度0なら急停止しても視界は動かない()
        {
            float vFast = HighlightMapping.MapAbsolute(25f, Phi, W, Slope(300f, 0f), L);
            float vStopped = HighlightMapping.MapAbsolute(25f, Phi, W, Slope(0f, 0f), L);
            Assert.AreEqual(0f, vFast - vStopped, Tolerance);
        }

        // ---------------- 角度の便利関数 ----------------

        [Test]
        public void 角度がマイナス180から180に収まる()
        {
            Assert.AreEqual(-170f, HighlightMapping.WrapAngle(190f), Tolerance);
            Assert.AreEqual(160f, HighlightMapping.WrapAngle(-200f), Tolerance);
        }

        [Test]
        public void 回転からヨー角を取り出せる()
        {
            var rotation = UnityEngine.Quaternion.Euler(-20f, 30f, 0f); // 上を 20° 向きながら右に 30°
            Assert.AreEqual(30f, HighlightMapping.YawOf(rotation, 0f), 0.01f);
            Assert.AreEqual(20f, HighlightMapping.PitchOf(rotation), 0.01f);
        }

        // ---------------- 反比例型の動的制御（DynamicModel.Hyperbolic） ----------------

        [Test]
        public void 反比例型_影響度が0ならどの角速度でも先行研究と同じ()
        {
            foreach (float omega in new[] { 0f, 10f, OmegaStd, 200f, 1000f })
            {
                Assert.AreEqual(S0, Hyper(omega, 0f), Tolerance, $"ω = {omega}");
            }
        }

        [Test]
        public void 反比例型_標準角速度なら影響度によらず先行研究と同じ()
        {
            foreach (float k in new[] { 0.2f, 0.5f, 1f })
            {
                Assert.AreEqual(S0, Hyper(OmegaStd, k), Tolerance, $"k = {k}");
            }
        }

        [Test]
        public void 反比例型_式どおりの値になる()
        {
            // 止まっているときは s_ref + k(1 − s_ref)。k = 1 のときだけ制御オフ（s = 1）
            Assert.AreEqual(1f, Hyper(0f, 1f), Tolerance);
            Assert.AreEqual(0.775f, Hyper(0f, 0.5f), Tolerance);
            // k = 1、s_ref = 0.55、s_min = 0.4、ω_std = 60 のときの値（式を手計算したもの）
            Assert.AreEqual(0.64f, Hyper(30f, 1f), Tolerance);
            Assert.AreEqual(0.4857f, Hyper(120f, 1f), Tolerance);
            Assert.AreEqual(0.4375f, Hyper(300f, 1f), Tolerance);
            // k は「反比例の曲線」と「先行研究の値」を混ぜる割合
            Assert.AreEqual((0.4857f + S0) / 2f, Hyper(120f, 0.5f), Tolerance);
        }

        [Test]
        public void 反比例型_速いほど傾きが小さくなり下限と1の間に収まる()
        {
            foreach (float k in new[] { 0.2f, 0.5f, 1f })
            {
                float previous = Hyper(0f, k);
                for (float omega = 5f; omega <= 1000f; omega += 5f)
                {
                    float s = Hyper(omega, k);
                    Assert.Less(s, previous, $"k = {k}, ω = {omega}");
                    Assert.Greater(s, SMin, "下限は下回らない");
                    Assert.LessOrEqual(s, 1f);
                    previous = s;
                }
            }
        }

        [Test]
        public void 反比例型_非常に速いと下限に近づくが届かない()
        {
            float s = Hyper(10000f, 1f);
            Assert.Greater(s, SMin);
            Assert.Less(s, SMin + 0.01f);
        }

        [Test]
        public void 反比例型_影響度は0から1の範囲に丸められる()
        {
            // 1 を超える k では傾きが 1 を超えたり下限を割ったりするので、1 として扱う
            Assert.AreEqual(Hyper(0f, 1f), Hyper(0f, 1.5f), Tolerance);
            Assert.AreEqual(Hyper(300f, 1f), Hyper(300f, 3f), Tolerance);
            Assert.AreEqual(S0, Hyper(0f, -1f), Tolerance);
        }

        [Test]
        public void 反比例型_下限と基準が同じなら基準のまま()
        {
            // そのまま計算すると ω = 0 で 0 ÷ 0 になる組み合わせ
            Assert.AreEqual(S0, HighlightMapping.SlopeFromOmegaHyperbolic(0f, OmegaStd, S0, 1f, S0), Tolerance);
            Assert.AreEqual(S0, HighlightMapping.SlopeFromOmegaHyperbolic(100f, OmegaStd, S0, 1f, S0), Tolerance);
        }

        [Test]
        public void 反比例型_左回り負の角速度でも絶対値で計算する()
        {
            Assert.AreEqual(Hyper(120f, 1f), Hyper(-120f, 1f), Tolerance);
        }

        [Test]
        public void 式の種類を指定して傾きを計算できる()
        {
            Assert.AreEqual(Slope(30f, 1f),
                HighlightMapping.DynamicSlope(DynamicModel.Linear, 30f, OmegaStd, S0, 1f, SMin), Tolerance);
            Assert.AreEqual(Hyper(30f, 1f),
                HighlightMapping.DynamicSlope(DynamicModel.Hyperbolic, 30f, OmegaStd, S0, 1f, SMin), Tolerance);
        }

        // ---------------- 2次型の動的制御（DynamicModel.Quadratic） ----------------

        [Test]
        public void 二次型_影響度が0ならどの角速度でも先行研究と同じ()
        {
            foreach (float omega in new[] { 0f, 10f, OmegaStd, 200f, 1000f })
            {
                Assert.AreEqual(S0, Quad(omega, 0f), Tolerance, $"ω = {omega}");
            }
        }

        [Test]
        public void 二次型_標準角速度なら影響度によらず先行研究と同じ()
        {
            foreach (float k in new[] { 0.2f, 0.5f, 1f })
            {
                Assert.AreEqual(S0, Quad(OmegaStd, k), Tolerance, $"k = {k}");
            }
        }

        [Test]
        public void 二次型_式どおりの値になる()
        {
            Assert.AreEqual(1f, Quad(0f, 1f), Tolerance);
            Assert.AreEqual(0.775f, Quad(0f, 0.5f), Tolerance);
            // k = 1：1 − 0.45 × (ω/60)²
            Assert.AreEqual(0.8875f, Quad(30f, 1f), Tolerance);
            Assert.AreEqual(0.746875f, Quad(45f, 1f), Tolerance);
            Assert.AreEqual(0.4555f, Quad(66f, 1f), Tolerance);
        }

        [Test]
        public void 二次型_速い側は下限で打ち切る()
        {
            // 式のままだと k = 1 では 90°/秒 で負になるので、下限 0.4 で打ち切る（約 69.3°/秒 から）
            Assert.Greater(Quad(69f, 1f), SMin);
            Assert.AreEqual(SMin, Quad(70f, 1f), Tolerance);
            Assert.AreEqual(SMin, Quad(90f, 1f), Tolerance);
            Assert.AreEqual(SMin, Quad(1000f, 1f), Tolerance);
        }

        [Test]
        public void 二次型_速くなっても傾きは増えず下限と1の間に収まる()
        {
            foreach (float k in new[] { 0.2f, 0.5f, 1f })
            {
                float previous = Quad(0f, k);
                for (float omega = 1f; omega <= 300f; omega += 1f)
                {
                    float s = Quad(omega, k);
                    Assert.LessOrEqual(s, previous + 1e-6f, $"k = {k}, ω = {omega}");
                    Assert.GreaterOrEqual(s, SMin - 1e-6f);
                    Assert.LessOrEqual(s, 1f);
                    previous = s;
                }
            }
        }

        [Test]
        public void 二次型_影響度は丸められ負の角速度は絶対値になる()
        {
            Assert.AreEqual(Quad(30f, 1f), Quad(30f, 2f), Tolerance);
            Assert.AreEqual(S0, Quad(30f, -1f), Tolerance);
            Assert.AreEqual(Quad(45f, 1f), Quad(-45f, 1f), Tolerance);
            Assert.AreEqual(Quad(45f, 1f),
                HighlightMapping.DynamicSlope(DynamicModel.Quadratic, 45f, OmegaStd, S0, 1f, SMin), Tolerance);
        }

        // ---------------- 幅 w の固定のしかた（WidthReference） ----------------

        [Test]
        public void 幅をvで固定するときは傾きが変わってもv上の幅はwのまま()
        {
            foreach (float s in new[] { 0.4f, 0.55f, 1f })
            {
                Assert.AreEqual(W, HighlightMapping.EffectiveWidth(WidthReference.Virtual, W, S0, s), Tolerance, $"s = {s}");
            }
        }

        [Test]
        public void 幅をrで固定すると基準の傾きではv固定と同じになる()
        {
            float width = HighlightMapping.EffectiveWidth(WidthReference.Real, W, S0, S0);
            Assert.AreEqual(W, width, Tolerance);
            for (int r = 0; r <= 90; r++)
            {
                Assert.AreEqual(Map(r), HighlightMapping.MapAbsolute(r, Phi, width, S0, L), Tolerance, $"r = {r}");
            }
        }

        [Test]
        public void 幅をrで固定すると傾きが変わってもr上の範囲は動かない()
        {
            float realWidth = HighlightMapping.RealWidth(W, S0);
            Assert.AreEqual(36.3636f, realWidth, Tolerance, "w / s_ref = 20 / 0.55");

            foreach (float s in new[] { 0.4f, 0.55f, 0.8f, 1f })
            {
                float width = HighlightMapping.EffectiveWidth(WidthReference.Real, W, S0, s);
                MappingEndpoints e = HighlightMapping.ComputeEndpoints(Phi, width, s);
                Assert.AreEqual(Phi - realWidth / 2f, e.R1, Tolerance, $"r₁（s = {s}）");
                Assert.AreEqual(Phi + realWidth / 2f, e.R2, Tolerance, $"r₂（s = {s}）");
                Assert.AreEqual(realWidth * s, e.V2 - e.V1, Tolerance, $"v 上の幅（s = {s}）");
            }
            Assert.AreEqual(14.5455f, HighlightMapping.EffectiveWidth(WidthReference.Real, W, S0, 0.4f), Tolerance);
        }

        [Test]
        public void 幅をrで固定して傾き1にすると制御なしと同じになる()
        {
            float width = HighlightMapping.EffectiveWidth(WidthReference.Real, W, S0, 1f);
            for (int r = 0; r <= 90; r++)
            {
                Assert.AreEqual(r, HighlightMapping.MapAbsolute(r, Phi, width, 1f, L), Tolerance, $"r = {r}");
            }
        }

        // テストを短く書くための補助関数
        // 動的制御の傾き s（標準角速度・基準の傾き・下限はテスト用の値）
        private static float Slope(float omega, float k)
        {
            return HighlightMapping.SlopeFromOmega(omega, OmegaStd, S0, k, SMin);
        }

        // 反比例型の傾き s（標準角速度・基準の傾き・下限はテスト用の値）
        private static float Hyper(float omega, float k)
        {
            return HighlightMapping.SlopeFromOmegaHyperbolic(omega, OmegaStd, S0, k, SMin);
        }

        // 2次型の傾き s
        private static float Quad(float omega, float k)
        {
            return HighlightMapping.SlopeFromOmegaQuadratic(omega, OmegaStd, S0, k, SMin);
        }

        // 滑らかな制御関数（元研究の最終形：φ = 45, w = 20, s = 0.55, L = 5）
        private static float Map(float r)
        {
            return HighlightMapping.MapAbsolute(r, Phi, W, S0, L);
        }

        // 角のある折れ線（L = 0）
        private static float Polyline(float r)
        {
            return HighlightMapping.MapAbsolute(r, Phi, W, S0, 0f);
        }
    }
}
