using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace HollowKit
{
    public enum CharmId
    {
        GatheringSwarm, Weaversong, GlowingWomb, Grimmchild,
        QuickSlash, MarkOfPride, FragileStrength,
        Dashmaster, Sprintmaster,
        QuickFocus, BaldurShell, ThornsOfAgony
    }

    /// <summary>
    /// Định nghĩa một charm. Tạo asset qua Create ▸ HollowKit ▸ Charm.
    /// Mỗi charm chạm vào ĐÚNG MỘT hệ thống khác nhau — đó là ràng buộc thiết kế:
    /// hai charm cùng cộng sát thương thì người chơi không có lựa chọn thật sự,
    /// chỉ có một cái tốt hơn cái kia.
    /// </summary>
    [CreateAssetMenu(menuName = "HollowKit/Charm", fileName = "Charm_")]
    public class CharmDefinition : ScriptableObject
    {
        public CharmId Id;
        public string DisplayName;
        [TextArea] public string Description;
        [Range(1, 5)] public int NotchCost = 1;
        public Sprite Icon;

        [Header("Hệ số nhân (1 = không đổi)")]
        public float MoveSpeedMul = 1f;
        public float DashCooldownMul = 1f;
        public float AttackCooldownMul = 1f;
        public float NailRangeMul = 1f;
        public float FocusTimeMul = 1f;

        [Header("Cộng thẳng")]
        public int NailDamageBonus = 0;
        public int SoulPerHitBonus = 0;
        public int HealAmountBonus = 0;

        [Header("Cờ hành vi")]
        public bool AllowDownDash = false;
        public bool ShellWhileFocusing = false;
        public bool ThornsOnDamage = false;
        public bool MagnetiseSoul = false;

        [Header("Companion")]
        public GameObject CompanionPrefab;
        public int CompanionCount = 0;
    }

    /// <summary>
    /// Quản lý bộ charm đang đeo và áp hệ số lên PlayerMovement / PlayerCombat / SoulSystem.
    ///
    /// Cách áp: cache giá trị GỐC một lần lúc Awake, rồi mỗi lần đổi loadout thì tính lại
    /// từ gốc. Không cộng dồn lên giá trị hiện tại — nếu làm vậy, tháo ra đeo vào vài lần
    /// là chỉ số trôi dần và không bao giờ về đúng ban đầu. Đây là lỗi kinh điển của
    /// hệ thống buff, nên nó được chặn ngay từ kiến trúc.
    /// </summary>
    [DisallowMultipleComponent]
    public class CharmSystem : MonoBehaviour
    {
        [Header("Notches")]
        public int TotalNotches = 11;
        [Tooltip("Cho phép đeo quá số notch đúng 1 charm cuối (overcharm) — đổi lại nhận sát thương gấp đôi.")]
        public bool AllowOvercharm = true;

        [Header("Danh mục")]
        public List<CharmDefinition> Catalogue = new List<CharmDefinition>();

        [Header("Events")]
        public UnityEvent<CharmId, bool> OnCharmToggled;
        public UnityEvent OnLoadoutChanged;
        public UnityEvent<Vector2> OnThornsBurst;

        public bool IsOvercharmed { get; private set; }
        public int NotchesUsed { get; private set; }
        public IReadOnlyCollection<CharmId> Equipped => _equipped;

        private readonly HashSet<CharmId> _equipped = new HashSet<CharmId>();
        private readonly List<GameObject> _companions = new List<GameObject>();

        private PlayerMovement _move;
        private PlayerCombat _combat;
        private SoulSystem _soul;
        private PlayerHealth _health;

        // Giá trị gốc — nguồn chân lý duy nhất để tính lại.
        private float _baseMoveSpeed, _baseDashCooldown, _baseAttackCooldown;
        private float _baseFocusTime, _baseHorizOffset, _baseVertOffset;
        private Vector2 _baseHorizBox, _baseVertBox;
        private int _baseNailDamage, _baseSoulPerHit, _baseHeal;

        private void Awake()
        {
            _move = GetComponent<PlayerMovement>();
            _combat = GetComponent<PlayerCombat>();
            _soul = GetComponent<SoulSystem>();
            _health = GetComponent<PlayerHealth>();

            _baseMoveSpeed = _move.MoveSpeed;
            _baseDashCooldown = _move.DashCooldown;
            _baseAttackCooldown = _combat.AttackCooldown;
            _baseHorizBox = _combat.HorizontalHitboxSize;
            _baseVertBox = _combat.VerticalHitboxSize;
            _baseHorizOffset = _combat.HorizontalHitboxOffset;
            _baseVertOffset = _combat.VerticalHitboxOffset;
            _baseNailDamage = _combat.NailDamage;
            _baseSoulPerHit = _soul.SoulPerNailHit;
            _baseFocusTime = _soul.FocusChannelTime;
            _baseHeal = _soul.HealAmount;
        }

        private void OnEnable()
        {
            if (_health != null) _health.OnDamaged.AddListener(HandleDamaged);
        }

        private void OnDisable()
        {
            if (_health != null) _health.OnDamaged.RemoveListener(HandleDamaged);
        }

        // ------------------------------------------------------------------
        public bool IsEquipped(CharmId id) => _equipped.Contains(id);

        public CharmDefinition Find(CharmId id) => Catalogue.Find(c => c != null && c.Id == id);

        public bool CanEquip(CharmId id)
        {
            if (_equipped.Contains(id)) return true;
            var def = Find(id);
            if (def == null) return false;
            if (NotchesUsed + def.NotchCost <= TotalNotches) return true;
            // Overcharm: chỉ hợp lệ khi đang CHƯA quá tải, và chỉ được vượt đúng một lần.
            return AllowOvercharm && NotchesUsed < TotalNotches;
        }

        public bool Toggle(CharmId id)
        {
            if (_equipped.Contains(id)) { _equipped.Remove(id); Rebuild(); OnCharmToggled?.Invoke(id, false); return true; }
            if (!CanEquip(id)) return false;
            _equipped.Add(id);
            Rebuild();
            OnCharmToggled?.Invoke(id, true);
            return true;
        }

        public void UnequipAll()
        {
            _equipped.Clear();
            Rebuild();
        }

        // ------------------------------------------------------------------
        private void Rebuild()
        {
            float moveMul = 1f, dashCdMul = 1f, atkCdMul = 1f, rangeMul = 1f, focusMul = 1f;
            int dmgBonus = 0, soulBonus = 0, healBonus = 0;
            bool downDash = false, shell = false, thorns = false, magnet = false;

            NotchesUsed = 0;
            foreach (var id in _equipped)
            {
                var d = Find(id);
                if (d == null) continue;
                NotchesUsed += d.NotchCost;

                moveMul   *= d.MoveSpeedMul;
                dashCdMul *= d.DashCooldownMul;
                atkCdMul  *= d.AttackCooldownMul;
                rangeMul  *= d.NailRangeMul;
                focusMul  *= d.FocusTimeMul;

                dmgBonus  += d.NailDamageBonus;
                soulBonus += d.SoulPerHitBonus;
                healBonus += d.HealAmountBonus;

                downDash |= d.AllowDownDash;
                shell    |= d.ShellWhileFocusing;
                thorns   |= d.ThornsOnDamage;
                magnet   |= d.MagnetiseSoul;
            }

            IsOvercharmed = NotchesUsed > TotalNotches;

            // Luôn tính từ giá trị gốc — không bao giờ từ giá trị hiện tại.
            _move.MoveSpeed    = _baseMoveSpeed * moveMul;
            _move.DashCooldown = _baseDashCooldown * dashCdMul;

            _combat.AttackCooldown = _baseAttackCooldown * atkCdMul;
            _combat.HorizontalHitboxSize = new Vector2(_baseHorizBox.x * rangeMul, _baseHorizBox.y);
            _combat.VerticalHitboxSize = new Vector2(_baseVertBox.x, _baseVertBox.y * rangeMul);
            _combat.HorizontalHitboxOffset = _baseHorizOffset * Mathf.Lerp(1f, rangeMul, 0.5f);
            _combat.VerticalHitboxOffset = _baseVertOffset * Mathf.Lerp(1f, rangeMul, 0.5f);
            _combat.NailDamage = _baseNailDamage + dmgBonus;

            _soul.SoulPerNailHit = _baseSoulPerHit + soulBonus;
            _soul.FocusChannelTime = _baseFocusTime * focusMul;
            _soul.HealAmount = _baseHeal + healBonus;

            AllowDownDash = downDash;
            ShellActive = shell;
            ThornsActive = thorns;
            SoulMagnet = magnet;

            RebuildCompanions();
            OnLoadoutChanged?.Invoke();
        }

        public bool AllowDownDash { get; private set; }
        public bool ShellActive { get; private set; }
        public bool ThornsActive { get; private set; }
        public bool SoulMagnet { get; private set; }

        /// <summary>Overcharm nhân đôi sát thương nhận vào — PlayerHealth gọi hàm này.</summary>
        public int ScaleIncomingDamage(int amount) => IsOvercharmed ? amount * 2 : amount;

        // ------------------------------------------------------------------
        private void RebuildCompanions()
        {
            foreach (var go in _companions) if (go != null) Destroy(go);
            _companions.Clear();

            foreach (var id in _equipped)
            {
                var d = Find(id);
                if (d == null || d.CompanionPrefab == null || d.CompanionCount <= 0) continue;
                for (int i = 0; i < d.CompanionCount; i++)
                {
                    var go = Instantiate(d.CompanionPrefab, transform.position, Quaternion.identity);
                    var comp = go.GetComponent<CharmCompanion>();
                    if (comp != null) comp.Bind(transform, i, d.CompanionCount);
                    _companions.Add(go);
                }
            }
        }

        private void HandleDamaged(int amount)
        {
            if (ThornsActive) OnThornsBurst?.Invoke(transform.position);
        }
    }

    /// <summary>
    /// Companion bám theo người chơi theo quỹ đạo lệch pha, để 3 con cùng loại
    /// không chồng lên nhau thành một khối.
    /// </summary>
    public class CharmCompanion : MonoBehaviour
    {
        public float OrbitRadius = 1.4f;
        public float OrbitSpeed = 2.2f;
        public float FollowLag = 6f;

        private Transform _owner;
        private float _phase;

        public void Bind(Transform owner, int index, int total)
        {
            _owner = owner;
            _phase = total <= 0 ? 0f : (index / (float)total) * Mathf.PI * 2f;
        }

        private void Update()
        {
            if (_owner == null) return;
            _phase += OrbitSpeed * Time.deltaTime;
            Vector2 target = (Vector2)_owner.position +
                             new Vector2(Mathf.Cos(_phase), Mathf.Sin(_phase) * 0.6f) * OrbitRadius;
            transform.position = Vector2.Lerp(transform.position, target, 1f - Mathf.Exp(-FollowLag * Time.deltaTime));
        }
    }
}
