using UnityEngine;
using UnityEngine.Events;

namespace HollowKit
{
    /// <summary>
    /// PHẦN 4 — Soul Meter & Focus (hồi máu).
    ///
    /// Về việc "tiêu hao 33 Soul sau 0.75s" vs "mất trắng Soul đã tiêu hao khi bị ngắt":
    /// hai yêu cầu đó chỉ nhất quán nếu Soul bị RÚT DẦN trong lúc gồng (đúng như bản gốc).
    /// Vì vậy ở đây Soul giảm tuyến tính theo tiến độ; tại mốc 0.75s tổng đã rút đúng bằng
    /// 33 và người chơi nhận 1 HP. Bị đánh giữa chừng -> dừng ngay, phần Soul đã rút mất
    /// trắng, không có máu.
    /// </summary>
    [DisallowMultipleComponent]
    public class SoulSystem : MonoBehaviour
    {
        // ------------------------------------------------------------------
        // PHẦN 4.1 — Soul Meter
        // ------------------------------------------------------------------
        [Header("Soul Meter")]
        public int MaxSoul = 99;
        [Tooltip("Soul cộng thêm cho mỗi cú chém Nail trúng địch.")]
        public int SoulPerNailHit = 11;

        // ------------------------------------------------------------------
        // PHẦN 4.2 — Focus / Heal
        // ------------------------------------------------------------------
        [Header("Focus / Heal")]
        public float FocusChannelTime = 0.75f;
        public int FocusCost = 33;
        public int HealAmount = 1;
        [Tooltip("Bắt buộc đứng trên mặt đất mới gồng được.")]
        public bool RequireGrounded = true;
        [Tooltip("Thả phím giữa chừng: false = mất Soul đã rút (giống bản gốc), true = hoàn lại.")]
        public bool RefundSoulOnManualRelease = false;

        [Header("Parry")]
        [Tooltip("Thời gian miễn nhiễm sát thương ngay sau khi gạt đòn thành công.")]
        public float ParryImmunityDuration = 0.25f;

        [Header("Input Bindings")]
        public KeyCode KeyFocus = KeyCode.C;

        // ------------------------------------------------------------------
        // Feedback hooks
        // ------------------------------------------------------------------
        [Header("Feedback")]
        public UnityEvent<int> OnSoulChanged;          // giá trị Soul hiện tại
        public UnityEvent OnFocusStarted;
        public UnityEvent<float> OnFocusProgress;      // 0..1
        public UnityEvent OnFocusCompleted;            // vòng sáng bảo vệ + SFX hồi máu
        public UnityEvent OnFocusInterrupted;
        public UnityEvent OnParryFlash;                // hiệu ứng loé sáng trắng

        // ------------------------------------------------------------------
        // Public state
        // ------------------------------------------------------------------
        public int CurrentSoul { get; private set; }
        public bool IsFocusing { get; private set; }
        public float FocusProgress => FocusChannelTime <= 0f ? 0f : Mathf.Clamp01(_focusTimer / FocusChannelTime);
        public bool HasParryImmunity => _parryImmunityTimer > 0f;
        public bool CanStartFocus => EvaluateFocusStartConditions();

        // ------------------------------------------------------------------
        private PlayerMovement _movement;
        private PlayerHealth _health;

        private float _focusTimer;
        private float _soulDrainedThisChannel;   // dùng float để rút mượt, quy tròn khi ghi vào CurrentSoul
        private float _soulFraction;
        private float _parryImmunityTimer;
        private bool _focusKeyHeld;

        // ==================================================================
        private void Awake()
        {
            _movement = GetComponent<PlayerMovement>();
            _health = GetComponent<PlayerHealth>();
            CurrentSoul = 0;
        }

        private void OnEnable()
        {
            if (_health != null) _health.OnDamaged.AddListener(HandleDamaged);
        }

        private void OnDisable()
        {
            if (_health != null) _health.OnDamaged.RemoveListener(HandleDamaged);
        }

        private void Update()
        {
            _focusKeyHeld = Input.GetKey(KeyFocus);
        }

        private void FixedUpdate()
        {
            float dt = Time.fixedDeltaTime;

            if (_parryImmunityTimer > 0f) _parryImmunityTimer -= dt;

            if (!IsFocusing)
            {
                if (_focusKeyHeld && EvaluateFocusStartConditions()) BeginFocus();
                return;
            }

            // Điều kiện duy trì: vẫn giữ phím, vẫn đứng đất, không bị dash/knockback kéo đi.
            if (!_focusKeyHeld)
            {
                EndFocus(completed: false, refund: RefundSoulOnManualRelease);
                return;
            }

            if (RequireGrounded && _movement != null && !_movement.IsGrounded)
            {
                EndFocus(completed: false, refund: false);
                return;
            }

            TickFocus(dt);
        }

        private bool EvaluateFocusStartConditions()
        {
            if (IsFocusing) return false;
            if (CurrentSoul < FocusCost) return false;
            if (_health != null && _health.IsFull) return false;
            if (_movement != null)
            {
                if (RequireGrounded && !_movement.IsGrounded) return false;
                if (_movement.IsDashing) return false;
            }
            return true;
        }

        private void BeginFocus()
        {
            IsFocusing = true;
            _focusTimer = 0f;
            _soulDrainedThisChannel = 0f;

            _movement?.CancelDash();
            _movement?.SetMovementLocked(true);   // tốc độ di chuyển khoá về 0

            OnFocusStarted?.Invoke();
            OnFocusProgress?.Invoke(0f);
        }

        private void TickFocus(float dt)
        {
            _focusTimer += dt;

            // Rút Soul tuyến tính: tổng đúng bằng FocusCost tại mốc FocusChannelTime.
            float targetDrained = Mathf.Min(FocusCost, FocusCost * (_focusTimer / FocusChannelTime));
            float delta = targetDrained - _soulDrainedThisChannel;
            if (delta > 0f)
            {
                _soulDrainedThisChannel = targetDrained;
                SpendSoulFractional(delta);
            }

            OnFocusProgress?.Invoke(FocusProgress);

            if (_focusTimer >= FocusChannelTime)
            {
                // Chốt cho khớp tuyệt đối 33 Soul, tránh sai số dồn của số thực.
                float remainder = FocusCost - _soulDrainedThisChannel;
                if (remainder > 0f) SpendSoulFractional(remainder);

                EndFocus(completed: true, refund: false);
            }
        }

        private void EndFocus(bool completed, bool refund)
        {
            if (!IsFocusing) return;

            IsFocusing = false;
            _movement?.SetMovementLocked(false);

            if (completed)
            {
                _health?.Heal(HealAmount);
                OnFocusCompleted?.Invoke();     // vòng sáng bảo vệ + âm thanh hồi máu
            }
            else
            {
                if (refund)
                {
                    GrantSoul(Mathf.RoundToInt(_soulDrainedThisChannel));
                }
                // Không refund: phần Soul đã rút MẤT TRẮNG, không hồi máu.
                OnFocusInterrupted?.Invoke();
            }

            _focusTimer = 0f;
            _soulDrainedThisChannel = 0f;
            _soulFraction = 0f;
            OnFocusProgress?.Invoke(0f);
        }

        // ==================================================================
        // API
        // ==================================================================

        /// <summary>PHẦN 4.1 — gọi từ PlayerCombat khi Nail trúng địch.</summary>
        public void GrantSoulOnNailHit() => GrantSoul(SoulPerNailHit);

        public void GrantSoul(int amount)
        {
            if (amount <= 0) return;
            int before = CurrentSoul;
            CurrentSoul = Mathf.Min(MaxSoul, CurrentSoul + amount);
            if (CurrentSoul != before) OnSoulChanged?.Invoke(CurrentSoul);
        }

        public bool TrySpendSoul(int amount)
        {
            if (CurrentSoul < amount) return false;
            CurrentSoul -= amount;
            OnSoulChanged?.Invoke(CurrentSoul);
            return true;
        }

        private void SpendSoulFractional(float amount)
        {
            _soulFraction += amount;
            int whole = Mathf.FloorToInt(_soulFraction);
            if (whole <= 0) return;

            _soulFraction -= whole;
            int before = CurrentSoul;
            CurrentSoul = Mathf.Max(0, CurrentSoul - whole);
            if (CurrentSoul != before) OnSoulChanged?.Invoke(CurrentSoul);
        }

        /// <summary>PHẦN 3.3 — gọi từ PlayerCombat sau khi parry thành công.</summary>
        public void TriggerParryImmunity()
        {
            _parryImmunityTimer = ParryImmunityDuration;
            OnParryFlash?.Invoke();
        }

        /// <summary>
        /// PHẦN 4.2 — Interruption. Bất kỳ sát thương nào cũng huỷ trạng thái gồng.
        /// Đăng ký qua PlayerHealth.OnDamaged nên không cần ai gọi thủ công.
        /// </summary>
        private void HandleDamaged(int amount)
        {
            if (IsFocusing) EndFocus(completed: false, refund: false);
        }

        /// <summary>Cho boss / cutscene ép huỷ Focus.</summary>
        public void ForceInterrupt() => EndFocus(completed: false, refund: false);
    }
}
