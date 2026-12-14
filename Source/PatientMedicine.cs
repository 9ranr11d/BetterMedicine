using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace BetterMedicine
{
    [StaticConstructorOnStartup]
    public static class HarmonyInit
    {
        static HarmonyInit()
        {
            new Harmony("9ranr11d.BetterMedicine").PatchAll(System.Reflection.Assembly.GetExecutingAssembly());
        }
    }

    // 소집(징집)된 의사의 치료에만 적용한다. 소집 안 한 평소 치료는 바닐라 그대로.
    // 1) 환자가 직접 들고 있는 약은 의료 등급과 상관없이 쓴다(자가 치료면 자기 소지품). 들려 보낸 약이면 쓰라는 뜻이므로.
    //    바닐라가 고른 약(의사 소지품, 등급 안)보다 좋거나 같으면 그 약으로 바꾼다. "약 없이" 등급이어도 소지 약은 쓴다.
    // 2) 의사 소지품은 바닐라 그대로(환자 등급 안).
    // 3) 의사·환자 둘 다 빈손이면 환자 주변 DonorRange 칸 안에서 멈춰 서 있는 우리 쪽 폰의 소지 약을 넘겨받아 쓴다(등급 무관,
    //    가장 좋은 약 → 가까운 사람). 걷는 중인 폰은 빼서 쫓아다니지 않게 하고, 그래도 멀어지면 Patch_CollectMedicineToils 가 포기시킨다.
    //    자가 치료(healer == patient)도 같은 규칙: 자기 소지품 → 주변 사람. 창고(맵)의 약은 보지 않는다(바닐라 징집 치료와 같음).
    // "치료 안 함"은 치료 자체를 하지 말라는 뜻이라 손대지 않는다.
    [HarmonyPatch(typeof(HealthAIUtility), nameof(HealthAIUtility.FindBestMedicine))]
    public static class Patch_FindBestMedicine
    {
        public static void Postfix(Pawn healer, Pawn patient, ref Thing __result)
        {
            if (healer == null || patient == null || !healer.Drafted) return;
            if (patient.Faction != Faction.OfPlayer) return;
            if (patient.playerSettings == null || patient.playerSettings.medCare == MedicalCareCategory.NoCare) return;
            if (Medicine.GetMedicineCountToFullyHeal(patient) <= 0) return;

            // 치료 도중 약을 다 써서 다음 약을 찾는 중(FindMoreMedicineToil)이면 남의 소지품에서 다시 꺼내 오는 단계가 없다
            // (꺼내 오기 토일은 처음 약을 붙잡아 둔 채 만들어짐). 처음 넘겨받을 때 필요한 만큼 의사 소지품으로 옮겨 왔으므로
            // 그 약(같은 종류)만 의사 소지품에서 고른다. 자가 치료면 자기 소지품 전부가 "환자 소지 약"이다.
            if (BorrowedMedicine.findingMoreFor != null)
            {
                Job cur = BorrowedMedicine.findingMoreFor;
                Thing own = healer.inventory?.innerContainer
                    .Where(m => m.def.IsMedicine && (healer == patient || BorrowedMedicine.WasBorrowed(cur, m.def)) && healer.CanReserve(m, 10, 1))
                    .OrderByDescending(Potency)
                    .FirstOrDefault();
                if (own != null && (__result == null || Potency(own) >= Potency(__result))) __result = own;
                return;
            }

            Thing carried = patient.inventory?.innerContainer
                .Where(m => m.def.IsMedicine && !m.IsForbidden(healer) && healer.CanReserve(m, 10, 1))
                .OrderByDescending(Potency)
                .FirstOrDefault();
            if (carried != null && (__result == null || Potency(carried) >= Potency(__result)))
            {
                __result = carried;
                return;
            }
            if (__result == null)
            {
                __result = FindDonorMedicine(healer, patient);
            }
        }

        public const float DonorRange = 5f;

        private static Thing FindDonorMedicine(Pawn healer, Pawn patient)
        {
            Map map = patient.MapHeld;
            if (map == null) return null;
            IntVec3 center = patient.PositionHeld;
            Thing best = null;
            float bestPotency = -1f, bestDist = float.MaxValue;
            IReadOnlyList<Pawn> pawns = map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer);
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn d = pawns[i];
                if (d == healer || d == patient || d.inventory == null) continue;
                float dist = d.Position.DistanceTo(center);
                if (dist > DonorRange) continue;
                if (d.pather != null && d.pather.Moving) continue;
                if (d.IsForbidden(healer) || !healer.CanReach(d, PathEndMode.Touch, Danger.Deadly)) continue;
                foreach (Thing m in d.inventory.innerContainer)
                {
                    if (!m.def.IsMedicine || m.IsForbidden(healer) || !healer.CanReserve(m, 10, 1)) continue;
                    float pot = Potency(m);
                    if (pot > bestPotency || (pot == bestPotency && dist < bestDist))
                    {
                        best = m;
                        bestPotency = pot;
                        bestDist = dist;
                    }
                }
            }
            return best;
        }

        private static float Potency(Thing t) => t.def.GetStatValueAbstract(StatDefOf.MedicalPotency);
    }

    // 주변 사람(환자도 의사도 아닌 소지자)에게서 약을 넘겨받으러 갈 때, 그 사람이 환자에게서 DonorRange 칸 넘게 멀어지거나
    // 다가가기 시작한 지 DonorGiveUpTicks 가 지나면 job 을 끝낸다(다시 치료 명령을 내리면 그때 서 있는 사람을 새로 고른다).
    // CollectMedicineToils 순서(1.7): 0 JumpIf 1 CheckItemCarriedByOtherPawn 2 reserve 3 goto B 4 pickup 5 dup 6 Jump
    // 7 goto C(소지자에게) 8 Wait 25 9 TakeFromOtherInventory — 7·8 에 조건을 단다. 개수가 다르면(게임 업데이트) 손대지 않는다.
    [HarmonyPatch(typeof(JobDriver_TendPatient), nameof(JobDriver_TendPatient.CollectMedicineToils))]
    public static class Patch_CollectMedicineToils
    {
        public const int DonorGiveUpTicks = 300; // 게임 시간 약 5초

        public static void Postfix(Pawn patient, Job job, List<Toil> __result)
        {
            Pawn holder = job.targetC.Pawn;
            if (!job.draftedTend || holder == null || holder == patient || __result == null || __result.Count != 10) return;
            Toil gotoHolder = __result[7], take = __result[8];
            int start = -1;
            bool TooFar() => holder.PositionHeld.DistanceTo(patient.PositionHeld) > Patch_FindBestMedicine.DonorRange;
            gotoHolder.AddPreInitAction(() => start = Find.TickManager.TicksGame);
            gotoHolder.FailOn(() => TooFar() || (start >= 0 && Find.TickManager.TicksGame - start > DonorGiveUpTicks));
            take.FailOn(TooFar);
        }
    }

    // 다른 폰 소지품의 약을 쓰려면 job.targetC 에 소지자가 있어야 한다(CollectMedicineToils 가 소지자에게 가서 꺼냄).
    // WorkGiver_Tend 는 채우지만 징집 치료 메뉴는 안 채우므로 시작할 때 채운다.
    [HarmonyPatch(typeof(JobDriver_TendPatient), nameof(JobDriver_TendPatient.Notify_Starting))]
    public static class Patch_TendPatient_Starting
    {
        public static void Postfix(JobDriver_TendPatient __instance)
        {
            Job job = __instance.job;
            if (job.targetC.IsValid) return;
            if (job.targetB.Thing?.ParentHolder is Pawn_InventoryTracker inv && inv.pawn != null && inv.pawn != __instance.pawn)
            {
                job.targetC = inv.pawn;
                if (job.draftedTend) BorrowedMedicine.Remember(job, job.targetB.Thing.def);
            }
        }
    }

    // 소집 치료에서 남(환자·주변 사람)에게서 넘겨받은 약 종류를 job 별로 기억한다(세이브 안 함, job 이 사라지면 같이 사라짐).
    public static class BorrowedMedicine
    {
        private static readonly ConditionalWeakTable<Job, HashSet<ThingDef>> table = new ConditionalWeakTable<Job, HashSet<ThingDef>>();
        public static Job findingMoreFor;

        public static void Remember(Job job, ThingDef def) => table.GetOrCreateValue(job).Add(def);

        public static bool WasBorrowed(Job job, ThingDef def) => table.TryGetValue(job, out var set) && set.Contains(def);
    }

    // 다음 약 찾기 동안만 표시를 켠다(FindBestMedicine 포스트픽스가 이 상황을 알아보게).
    [HarmonyPatch(typeof(JobDriver_TendPatient), nameof(JobDriver_TendPatient.FindMoreMedicineToil))]
    public static class Patch_FindMoreMedicineToil
    {
        public static void Postfix(Job job, Toil __result)
        {
            if (!job.draftedTend) return;
            System.Action orig = __result.initAction;
            __result.initAction = () =>
            {
                BorrowedMedicine.findingMoreFor = job;
                try { orig?.Invoke(); }
                finally { BorrowedMedicine.findingMoreFor = null; }
            };
        }
    }

    // 바닐라 JobDriver_TendPatient 의 전역 FailOn 은 "환자 의료 등급이 허용하지 않는 약이면 실패"를 검사한다.
    // 위 패치가 소집 치료에 등급 밖 소지 약을 골라 주면 job 이 시작 직후 조용히 실패하므로(2026-12-14 노트 자가치료 안 됨),
    // 소집 치료 job 의 종료·실패 조건을 평가하는 동안만 AllowsMedicine 을 통과시킨다. "치료 안 함"은 그대로 막는다.
    [HarmonyPatch(typeof(JobDriver), "CheckCurrentToilEndOrFail")]
    public static class Patch_DraftedTendGradeScope
    {
        [System.ThreadStatic] public static bool active;

        public static void Prefix(JobDriver __instance, out bool __state)
        {
            __state = active;
            if (__instance is JobDriver_TendPatient && __instance.job != null && __instance.job.draftedTend) active = true;
        }

        public static System.Exception Finalizer(System.Exception __exception, bool __state)
        {
            active = __state;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(MedicalCareUtility), nameof(MedicalCareUtility.AllowsMedicine))]
    public static class Patch_AllowsMedicine_DraftedTend
    {
        public static void Postfix(MedicalCareCategory cat, ref bool __result)
        {
            if (!__result && Patch_DraftedTendGradeScope.active && cat != MedicalCareCategory.NoCare) __result = true;
        }
    }
}
