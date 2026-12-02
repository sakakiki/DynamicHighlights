// =====================================================================
// ControllerInput.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   VR コントローラーのトリガーとスティックを読むスクリプトです。
//   HMD が無いときも試せるように、キーボードでも同じ操作ができます。
//
// 【操作の対応】
//   トリガーを引く       … コントローラーのトリガー（左右どちらでも）／ キーボードの T
//   スティックを左右に倒す … コントローラーのスティック            ／ キーボードの ← →
//   決定                 … トリガー                               ／ キーボードの Enter か T
//
// 【InputAction（インプットアクション）とは】
//   Unity の Input System の仕組みで、「どのボタンが押されたら何が起きたことにするか」を
//   まとめて指定する道具です。1つの操作に、複数の機器のボタン（バインディング）を割り当てられます。
//   <XRController> は「VR のコントローラーすべて」という意味の指定です。
//
// 【他のファイルとの関係】
//   StandardOmegaMeasurementMode.cs（測定）と CandidateEvaluationMode.cs（採点）が読み取ります。
//   [DefaultExecutionOrder(-200)] で、他のスクリプトより先に「このフレームの押され方」を調べます。
// =====================================================================

using UnityEngine;
using UnityEngine.InputSystem;

namespace DynamicHighlights
{
    /// <summary>
    /// コントローラー（とキーボード）の入力をまとめて読むコンポーネントです。
    /// </summary>
    [DefaultExecutionOrder(-200)]
    public class ControllerInput : MonoBehaviour
    {
        private const float PressThreshold = 0.5f; // トリガーをこれ以上引いたら「引いている」
        private const float StickThreshold = 0.6f; // スティックをこれ以上倒したら1段階動かす
        private const float StickRelease = 0.3f;   // ここまで戻すと、次の1段階を受け付ける

        private InputAction _trigger; // トリガー（0〜1 の値）
        private InputAction _stick;   // スティック（左右・上下）

        private bool _wasHeld;        // 前のフレームでトリガーを引いていたか
        private bool _stickArmed = true; // スティックがいったん中央に戻ったか

        /// <summary>トリガーを引いている間 true</summary>
        public bool TriggerHeld { get; private set; }

        /// <summary>このフレームでトリガーを引いた瞬間だけ true</summary>
        public bool TriggerPressedThisFrame { get; private set; }

        /// <summary>このフレームで「決定」した瞬間だけ true（トリガー、または Enter）</summary>
        public bool ConfirmPressedThisFrame { get; private set; }

        /// <summary>このフレームの左右の操作：右 +1、左 −1、なし 0</summary>
        public int StickStep { get; private set; }

        private void OnEnable()
        {
            _trigger = new InputAction("Trigger", InputActionType.Value);
            _trigger.AddBinding("<XRController>/trigger");
            _trigger.AddBinding("<XRController>/triggerPressed");
            _trigger.AddBinding("<Keyboard>/t");
            _trigger.Enable();

            // {Primary2DAxis} は「主スティック」という用途（usage）で指定する書き方
            _stick = new InputAction("Stick", InputActionType.Value, expectedControlType: "Vector2");
            _stick.AddBinding("<XRController>/{Primary2DAxis}");
            _stick.Enable();
        }

        private void OnDisable()
        {
            _trigger?.Disable();
            _trigger?.Dispose();
            _stick?.Disable();
            _stick?.Dispose();
        }

        private void Update()
        {
            Keyboard keyboard = Keyboard.current;

            // ① トリガー
            TriggerHeld = _trigger.ReadValue<float>() > PressThreshold;
            TriggerPressedThisFrame = TriggerHeld && !_wasHeld; // 前は引いていなくて、今は引いている
            _wasHeld = TriggerHeld;

            bool enter = keyboard != null &&
                         (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame);
            ConfirmPressedThisFrame = TriggerPressedThisFrame || enter;

            // ② 左右の操作（倒しっぱなしでは1回だけ。中央に戻すと次を受け付ける）
            StickStep = 0;
            float x = _stick.ReadValue<Vector2>().x;
            if (_stickArmed && Mathf.Abs(x) >= StickThreshold)
            {
                StickStep = x > 0f ? 1 : -1;
                _stickArmed = false;
            }
            else if (Mathf.Abs(x) <= StickRelease)
            {
                _stickArmed = true;
            }

            if (keyboard != null)
            {
                if (keyboard.rightArrowKey.wasPressedThisFrame) StickStep = 1;
                if (keyboard.leftArrowKey.wasPressedThisFrame) StickStep = -1;
            }
        }
    }
}
