using UnityEngine;

namespace HollowKit
{
    /// <summary>
    /// PHẦN 1 + PHẦN 2 — Movement, physics, wall interaction and the Mothwing Cloak dash.
    ///
    /// Design notes (why it feels like Hollow Knight):
    ///  * Gravity is applied manually (rb.gravityScale = 0) so that variable jump height,
    ///    dash gravity suspension and wall-slide clamping are all a single, readable pipeline.
    ///  * Input is SAMPLED in Update (render rate, never drops a press) but CONSUMED in
    ///    FixedUpdate (physics rate, deterministic). Every press travels through a short
    ///    buffer so a FixedUpdate that runs 0 or 2 times in a frame cannot eat or duplicate it.
    ///  * Nothing allocates per frame: all physics queries use the ContactFilter2D overloads
    ///    writing into pre-allocated buffers. No GC spikes -> no frame stutter.
    /// </summary>
    [RequireComponent(typeof(Rigidbody2D))]
    [RequireComponent(typeof(BoxCollider2D))]
    [DisallowMultipleComponent]
    public class PlayerMovement : MonoBehaviour
    {
        // ------------------------------------------------------------------
        // PHẦN 1.1 — Horizontal Movement
        // ------------------------------------------------------------------
        [Header("Horizontal Movement")]
        [Tooltip("Tốc độ tối đa khi chạy bộ.")]
        public float MoveSpeed = 8.0f;
        [Tooltip("Độ bắt tốc khi bắt đầu nhấn phím di chuyển.")]
        public float Acceleration = 50.0f;
        [Tooltip("Độ giảm tốc khi thả phím - snappy stop, không trượt băng.")]
        public float Deceleration = 60.0f;
        [Tooltip("Hệ số điều khiển ngang khi ở trên không.")]
        [Range(0f, 1f)] public float AirControlMultiplier = 0.85f;

        // ------------------------------------------------------------------
        // PHẦN 1.2 — Variable Jump Height & Gravity
        // ------------------------------------------------------------------
        [Header("Jump & Gravity")]
        [Tooltip("Vận tốc dọc ban đầu khi nhấn nút nhảy.")]
        public float BaseJumpForce = 12.0f;
        [Tooltip("Trọng lực tiêu chuẩn.")]
        public float Gravity = 30.0f;
        [Tooltip("Nhả nút nhảy giữa chừng -> nhân trọng lực này (short hop).")]
        public float JumpReleaseGravityMultiplier = 2.5f;
        [Tooltip("Terminal velocity.")]
        public float MaxFallSpeed = 25.0f;

        // ------------------------------------------------------------------
        // PHẦN 1.3 — Input Buffering & Coyote Time
        // ------------------------------------------------------------------
        [Header("Input Assists")]
        public float CoyoteTimeWindow = 0.12f;
        public float JumpBufferWindow = 0.10f;
        [Tooltip("Buffer riêng cho Dash. Giải quyết trường hợp FixedUpdate không chạy trong frame vừa nhấn.")]
        public float DashBufferWindow = 0.08f;

        // ------------------------------------------------------------------
        // PHẦN 1.4 — Wall Slide & Wall Jump
        // ------------------------------------------------------------------
        [Header("Wall Slide / Wall Jump")]
        public float WallSlideSpeed = 3.5f;
        public float WallJumpForceX = 10.0f;
        public float WallJumpForceY = 11.0f;
        [Tooltip("Khoá điều khiển ngang sau khi búng tường để không dính ngược lại.")]
        public float WallJumpControlLock = 0.15f;

        // ------------------------------------------------------------------
        // PHẦN 2 — Mothwing Cloak (Dash)
        // ------------------------------------------------------------------
        [Header("Dash — Mothwing Cloak")]
        public float DashSpeed = 22.0f;
        public float DashDuration = 0.20f;
        public float DashCooldown = 0.45f;
        [Tooltip("Số lần dash được phép trước khi chạm đất lại.")]
        public int AirDashCharges = 1;
        [Tooltip("Kết thúc dash sớm khi đâm vào tường, tránh 'mài tường' và phí cooldown.")]
        public bool CancelDashOnWall = true;

        // ------------------------------------------------------------------
        // Collision probing
        // ------------------------------------------------------------------
        [Header("Collision Probes")]
        public LayerMask GroundLayer;
        [Tooltip("Khoảng dò tiếp đất. Nhỏ nhưng lớn hơn skin width của Box2D.")]
        public float GroundProbeDistance = 0.06f;
        public float WallProbeDistance = 0.06f;
        [Tooltip("Thu hẹp probe theo chiều ngang để không bám mép khi vừa rời gờ.")]
        public float ProbeInset = 0.02f;

        [Header("Input Bindings")]
        public KeyCode KeyLeft = KeyCode.LeftArrow;
        public KeyCode KeyRight = KeyCode.RightArrow;
        public KeyCode KeyLeftAlt = KeyCode.A;
        public KeyCode KeyRightAlt = KeyCode.D;
        public KeyCode KeyJump = KeyCode.Space;
        public KeyCode KeyDash = KeyCode.X;

        // ------------------------------------------------------------------
        // Public read-only state — consumed by PlayerCombat / SoulSystem / animation
        // ------------------------------------------------------------------
        public bool IsGrounded { get; private set; }
        public bool IsDashing { get; private set; }
        /// <summary>PHẦN 2 — DashIFrames. True trong suốt DashDuration.</summary>
        public bool IsInvincible { get; private set; }
        public bool IsWallSliding { get; private set; }
        public bool IsMovementLocked { get; private set; }
        public int FacingDirection { get; private set; } = 1;
        public int WallDirection { get; private set; }          // -1 tường trái, +1 tường phải, 0 không có
        public float HorizontalInput { get; private set; }
        public Vector2 Velocity => GetVelocity();

        // Telemetry (hữu ích cho debug overlay)
        public float CoyoteTimer => _coyoteTimer;
        public float JumpBufferTimer => _jumpBufferTimer;
        public float DashCooldownTimer => _dashCooldownTimer;
        public int DashChargesLeft => _dashCharges;

        // ------------------------------------------------------------------
        // Internals
        // ------------------------------------------------------------------
        private Rigidbody2D _rb;
        private BoxCollider2D _box;

        private float _coyoteTimer;
        private float _jumpBufferTimer;
        private float _dashBufferTimer;
        private float _wallJumpLockTimer;
        private float _dashTimer;
        private float _dashCooldownTimer;
        private int _dashCharges;
        private int _dashDirection;

        private bool _jumpHeld;
        private bool _isRisingFromJump;   // đang trong pha bay lên của cú nhảy do người chơi khởi xướng
        private bool _wallTouchLeft;
        private bool _wallTouchRight;
        private bool _movementLockRequested;

        // Non-alloc query state
        private readonly Collider2D[] _probeHits = new Collider2D[4];
        private ContactFilter2D _groundFilter;

        private const float Epsilon = 0.0001f;

        // ==================================================================
        private void Awake()
        {
            _rb = GetComponent<Rigidbody2D>();
            _box = GetComponent<BoxCollider2D>();

            _rb.bodyType = RigidbodyType2D.Dynamic;
            _rb.gravityScale = 0f;                                   // trọng lực do script quản lý
            _rb.freezeRotation = true;
            _rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
            _rb.interpolation = RigidbodyInterpolation2D.Interpolate; // chống frame stutter khi render != physics rate

            // EDGE CASE — "va chạm kẹt tường": ma sát mặc định của Unity khiến nhân vật
            // dính lại khi áp sát tường trên không. Vật liệu không ma sát + không nảy
            // là cách sửa gốc rễ, thay vì hack lại velocity mỗi frame.
            var frictionless = new PhysicsMaterial2D("Player_Frictionless")
            {
                friction = 0f,
                bounciness = 0f
            };
            _box.sharedMaterial = frictionless;
            _rb.sharedMaterial = frictionless;

            _groundFilter = new ContactFilter2D
            {
                useLayerMask = true,
                layerMask = GroundLayer,
                useTriggers = false
            };

            _dashCharges = AirDashCharges;
        }

        // ==================================================================
        // INPUT — sampled at render rate. Chỉ ghi vào buffer, không xử lý logic.
        // ==================================================================
        private void Update()
        {
            float raw = 0f;
            if (Input.GetKey(KeyLeft) || Input.GetKey(KeyLeftAlt)) raw -= 1f;
            if (Input.GetKey(KeyRight) || Input.GetKey(KeyRightAlt)) raw += 1f;
            HorizontalInput = raw;

            if (Input.GetKeyDown(KeyJump)) _jumpBufferTimer = JumpBufferWindow;
            if (Input.GetKeyDown(KeyDash)) _dashBufferTimer = DashBufferWindow;

            _jumpHeld = Input.GetKey(KeyJump);

            // Nhả nút nhảy -> chấm dứt pha "giữ nút" ngay lập tức (variable jump height).
            if (Input.GetKeyUp(KeyJump)) _isRisingFromJump = false;

            if (raw != 0f && !IsDashing && _wallJumpLockTimer <= 0f)
                FacingDirection = raw > 0f ? 1 : -1;
        }

        // ==================================================================
        // PHYSICS — deterministic, chạy ở fixed rate.
        // ==================================================================
        private void FixedUpdate()
        {
            float dt = Time.fixedDeltaTime;

            TickTimers(dt);
            ProbeEnvironment();
            UpdateCoyoteTime(dt);

            Vector2 v = GetVelocity();

            // Thứ tự ưu tiên hành động — xem ResolveActions để biết cách xử lý
            // xung đột đầu vào giữa Dash và Jump.
            ResolveActions(ref v);

            if (IsDashing) TickDash(ref v, dt);
            else
            {
                ApplyHorizontal(ref v, dt);
                ApplyWallSlide(ref v);
                ApplyGravity(ref v, dt);
            }

            SetVelocity(v);
        }

        private void TickTimers(float dt)
        {
            if (_jumpBufferTimer > 0f) _jumpBufferTimer -= dt;
            if (_dashBufferTimer > 0f) _dashBufferTimer -= dt;
            if (_wallJumpLockTimer > 0f) _wallJumpLockTimer -= dt;
            if (_dashCooldownTimer > 0f) _dashCooldownTimer -= dt;
        }

        // ------------------------------------------------------------------
        // Ground / wall detection
        // ------------------------------------------------------------------
        private void ProbeEnvironment()
        {
            Bounds b = _box.bounds;
            bool wasGrounded = IsGrounded;

            // Ground: hộp mỏng ngay dưới chân, thu hẹp 2 bên để không "bám" mép tường.
            Vector2 groundCenter = new Vector2(b.center.x, b.min.y - GroundProbeDistance * 0.5f);
            Vector2 groundSize = new Vector2(Mathf.Max(0.02f, b.size.x - ProbeInset * 2f), GroundProbeDistance);
            IsGrounded = Overlap(groundCenter, groundSize);

            _wallTouchLeft = ProbeWall(b, -1);
            _wallTouchRight = ProbeWall(b, +1);
            WallDirection = _wallTouchRight ? 1 : (_wallTouchLeft ? -1 : 0);

            if (IsGrounded && !wasGrounded)
            {
                // Tiếp đất: nạp lại toàn bộ tài nguyên trên không.
                ResetAirActions();
                _isRisingFromJump = false;
            }
        }

        /// <summary>
        /// EDGE CASE — "corner snag": chỉ coi là chạm tường khi CẢ hai điểm dò trên và dưới
        /// đều chạm. Một góc lồi đơn lẻ sẽ không kích hoạt wall slide / wall jump sai.
        /// </summary>
        private bool ProbeWall(Bounds b, int dir)
        {
            float x = (dir > 0 ? b.max.x : b.min.x) + dir * WallProbeDistance * 0.5f;
            Vector2 size = new Vector2(WallProbeDistance, b.size.y * 0.28f);

            Vector2 upper = new Vector2(x, b.center.y + b.size.y * 0.26f);
            Vector2 lower = new Vector2(x, b.center.y - b.size.y * 0.26f);

            return Overlap(upper, size) && Overlap(lower, size);
        }

        private bool Overlap(Vector2 center, Vector2 size)
        {
            int count = Physics2D.OverlapBox(center, size, 0f, _groundFilter, _probeHits);
            for (int i = 0; i < count; i++)
            {
                if (_probeHits[i] != null && _probeHits[i].attachedRigidbody != _rb) return true;
            }
            return false;
        }

        private void UpdateCoyoteTime(float dt)
        {
            if (IsGrounded) _coyoteTimer = CoyoteTimeWindow;
            else if (_coyoteTimer > 0f) _coyoteTimer -= dt;
        }

        // ------------------------------------------------------------------
        // XUNG ĐỘT ĐẦU VÀO DASH <-> JUMP
        //
        // Quy tắc, theo đúng thứ tự:
        //   1. Wall Jump  — nếu đang bám tường và có lệnh nhảy trong buffer.
        //   2. Ground/Coyote Jump.
        //   3. Dash.
        //
        // Nhấn Jump + Dash cùng frame:
        //   - Có nhảy hợp lệ (đất / coyote / tường) -> NHẢY thắng. Lệnh dash vẫn nằm
        //     trong buffer 0.08s nên nó nổ ngay bước vật lý kế tiếp => ra đòn "jump-dash".
        //   - Không có nhảy hợp lệ -> DASH thắng, lệnh nhảy nằm trong buffer 0.1s và sẽ
        //     tự kích hoạt khi tiếp đất.
        // Nhấn Jump trong lúc đang Dash:
        //   - Nếu có nhảy hợp lệ, nhảy HUỶ dash và giữ lại quán tính ngang của dash.
        //   - Nếu không, lệnh nằm trong buffer.
        // ------------------------------------------------------------------
        private void ResolveActions(ref Vector2 v)
        {
            bool wantsJump = _jumpBufferTimer > 0f;
            bool canWallJump = !IsGrounded && WallDirection != 0;
            bool canGroundJump = _coyoteTimer > 0f;

            if (wantsJump && canWallJump)
            {
                DoWallJump(ref v);
                return;
            }

            if (wantsJump && canGroundJump)
            {
                DoJump(ref v);
                return;
            }

            if (_dashBufferTimer > 0f && CanDash())
            {
                DoDash(ref v);
            }
        }

        private void DoJump(ref Vector2 v)
        {
            if (IsDashing) EndDash(preserveMomentum: true, ref v);

            v.y = BaseJumpForce;
            _isRisingFromJump = true;

            // Tiêu thụ cả hai: không cho phép một lần nhấn tạo ra hai cú nhảy.
            _jumpBufferTimer = 0f;
            _coyoteTimer = 0f;
        }

        private void DoWallJump(ref Vector2 v)
        {
            if (IsDashing) EndDash(preserveMomentum: false, ref v);

            int away = -WallDirection;
            v.x = away * WallJumpForceX;
            v.y = WallJumpForceY;

            FacingDirection = away;
            _isRisingFromJump = true;
            _wallJumpLockTimer = WallJumpControlLock;  // khoá điều khiển ngang 0.15s
            _jumpBufferTimer = 0f;
            _coyoteTimer = 0f;

            // Wall jump nạp lại dash — đúng như bản gốc, cho phép chuỗi tường->dash.
            ResetAirActions();
        }

        private bool CanDash()
        {
            if (IsMovementLocked) return false;      // đang Focus
            if (IsDashing) return false;
            if (_dashCooldownTimer > 0f) return false;
            return IsGrounded || _dashCharges > 0;
        }

        private void DoDash(ref Vector2 v)
        {
            _dashDirection = HorizontalInput != 0f ? (int)Mathf.Sign(HorizontalInput) : FacingDirection;
            FacingDirection = _dashDirection;

            IsDashing = true;
            IsInvincible = true;                     // DashIFrames
            IsWallSliding = false;
            _dashTimer = DashDuration;
            _dashCooldownTimer = DashCooldown;
            _dashBufferTimer = 0f;
            _isRisingFromJump = false;

            if (!IsGrounded) _dashCharges--;

            v.x = _dashDirection * DashSpeed;
            v.y = 0f;                                // triệt tiêu hoàn toàn vector dọc
        }

        private void TickDash(ref Vector2 v, float dt)
        {
            _dashTimer -= dt;
            v.x = _dashDirection * DashSpeed;
            v.y = 0f;                                // Gravity = 0 trong suốt DashDuration

            // EDGE CASE — dash đâm tường: kết thúc sớm thay vì mài vào tường hết 0.2s.
            bool intoWall = (_dashDirection > 0 && _wallTouchRight) || (_dashDirection < 0 && _wallTouchLeft);
            if (_dashTimer <= 0f || (CancelDashOnWall && intoWall))
            {
                EndDash(preserveMomentum: !intoWall, ref v);
            }
        }

        private void EndDash(bool preserveMomentum, ref Vector2 v)
        {
            IsDashing = false;
            IsInvincible = false;
            _dashTimer = 0f;

            if (!preserveMomentum) v.x = 0f;
            else v.x = Mathf.Clamp(v.x, -MoveSpeed * 1.35f, MoveSpeed * 1.35f); // xả quán tính mượt về tốc độ chạy
        }

        // ------------------------------------------------------------------
        private void ApplyHorizontal(ref Vector2 v, float dt)
        {
            // Trong 0.15s sau wall jump, bỏ qua input ngang -> không dính ngược vào tường.
            if (_wallJumpLockTimer > 0f) return;

            if (IsMovementLocked)
            {
                // PHẦN 4 — Focus khoá tốc độ về 0 ngay lập tức.
                v.x = 0f;
                return;
            }

            float target = HorizontalInput * MoveSpeed;
            bool accelerating = Mathf.Abs(target) > Epsilon;
            float rate = accelerating ? Acceleration : Deceleration;

            if (!IsGrounded) rate *= AirControlMultiplier;

            v.x = Mathf.MoveTowards(v.x, target, rate * dt);
        }

        private void ApplyWallSlide(ref Vector2 v)
        {
            IsWallSliding = false;
            if (IsGrounded || WallDirection == 0 || v.y > 0f) return;

            // Chỉ trượt khi người chơi chủ động ép vào tường.
            bool pressingIntoWall = Mathf.Abs(HorizontalInput) > Epsilon &&
                                    Mathf.Sign(HorizontalInput) == WallDirection;
            if (!pressingIntoWall) return;

            IsWallSliding = true;
            if (v.y < -WallSlideSpeed) v.y = -WallSlideSpeed;
        }

        private void ApplyGravity(ref Vector2 v, float dt)
        {
            float g = Gravity;

            // Short hop: chỉ nhân trọng lực khi đang BAY LÊN và người chơi đã nhả nút.
            if (v.y > 0f && _isRisingFromJump && !_jumpHeld)
                g *= JumpReleaseGravityMultiplier;

            v.y -= g * dt;

            if (v.y < -MaxFallSpeed) v.y = -MaxFallSpeed;   // terminal velocity
            if (IsWallSliding && v.y < -WallSlideSpeed) v.y = -WallSlideSpeed;
        }

        // ==================================================================
        // API cho PlayerCombat / SoulSystem
        // ==================================================================

        /// <summary>PHẦN 3.2 — Pogo Bounce. Ghi đè vận tốc dọc và nạp lại tài nguyên trên không.</summary>
        public void ApplyPogoBounce(float upwardBounceForce)
        {
            Vector2 v = GetVelocity();

            if (IsDashing) EndDash(preserveMomentum: true, ref v);

            v.y = upwardBounceForce;      // ghi đè tuyệt đối, không cộng dồn
            SetVelocity(v);

            _isRisingFromJump = false;    // pogo không phải cú nhảy do giữ nút -> không bị cắt bởi JumpReleaseGravity
            ResetAirActions();
        }

        /// <summary>Bật/tắt khoá di chuyển (Focus, cutscene, stagger...).</summary>
        public void SetMovementLocked(bool locked)
        {
            _movementLockRequested = locked;
            IsMovementLocked = locked;

            if (locked)
            {
                Vector2 v = GetVelocity();
                v.x = 0f;
                SetVelocity(v);
            }
        }

        /// <summary>Knockback khi trúng đòn. Huỷ dash và mọi trạng thái đang giữ.</summary>
        public void ApplyKnockback(Vector2 force, float controlLockDuration = 0.2f)
        {
            Vector2 v = force;
            if (IsDashing) EndDash(preserveMomentum: false, ref v);

            SetVelocity(force);
            _wallJumpLockTimer = Mathf.Max(_wallJumpLockTimer, controlLockDuration);
            _isRisingFromJump = false;
        }

        /// <summary>Nạp lại dash trên không (tiếp đất, pogo, wall jump).</summary>
        public void ResetAirActions()
        {
            _dashCharges = AirDashCharges;
        }

        /// <summary>Cho phép hệ thống ngoài (ví dụ Focus) huỷ dash giữa chừng.</summary>
        public void CancelDash()
        {
            if (!IsDashing) return;
            Vector2 v = GetVelocity();
            EndDash(preserveMomentum: false, ref v);
            SetVelocity(v);
        }

        // ------------------------------------------------------------------
        // Rigidbody2D velocity — tương thích cả Unity 6 (linearVelocity) lẫn cũ hơn (velocity)
        // ------------------------------------------------------------------
        private Vector2 GetVelocity()
        {
#if UNITY_6000_0_OR_NEWER
            return _rb.linearVelocity;
#else
            return _rb.velocity;
#endif
        }

        private void SetVelocity(Vector2 v)
        {
#if UNITY_6000_0_OR_NEWER
            _rb.linearVelocity = v;
#else
            _rb.velocity = v;
#endif
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            var box = GetComponent<BoxCollider2D>();
            if (box == null) return;
            Bounds b = box.bounds;

            Gizmos.color = Color.green;
            Gizmos.DrawWireCube(
                new Vector3(b.center.x, b.min.y - GroundProbeDistance * 0.5f, 0f),
                new Vector3(Mathf.Max(0.02f, b.size.x - ProbeInset * 2f), GroundProbeDistance, 0f));

            Gizmos.color = Color.cyan;
            for (int dir = -1; dir <= 1; dir += 2)
            {
                float x = (dir > 0 ? b.max.x : b.min.x) + dir * WallProbeDistance * 0.5f;
                var size = new Vector3(WallProbeDistance, b.size.y * 0.28f, 0f);
                Gizmos.DrawWireCube(new Vector3(x, b.center.y + b.size.y * 0.26f, 0f), size);
                Gizmos.DrawWireCube(new Vector3(x, b.center.y - b.size.y * 0.26f, 0f), size);
            }
        }
#endif
    }
}
