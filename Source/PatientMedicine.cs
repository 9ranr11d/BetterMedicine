using System.Linq;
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

    // 환자 소지품의 약도 후보로 본다. 바닐라는 의사 소지품 → 맵 → (둘 다 없을 때) 정착지 동물 짐만 본다.
    // 환자 약이 바닐라가 고른 약보다 좋거나 같으면 환자 약을 쓴다(징집 치료 onlyUseInventory 포함).
    [HarmonyPatch(typeof(HealthAIUtility), nameof(HealthAIUtility.FindBestMedicine))]
    public static class Patch_FindBestMedicine
    {
        public static void Postfix(Pawn healer, Pawn patient, ref Thing __result)
        {
            if (healer == null || patient == null || healer == patient) return;
            if (patient.Faction != Faction.OfPlayer || patient.inventory == null) return;
            if (patient.playerSettings == null || (int)patient.playerSettings.medCare <= 1) return;
            if (Medicine.GetMedicineCountToFullyHeal(patient) <= 0) return;

            MedicalCareCategory care = patient.playerSettings.medCare;
            Thing best = patient.inventory.innerContainer
                .Where(m => m.def.IsMedicine && care.AllowsMedicine(m.def) && !m.IsForbidden(healer) && healer.CanReserve(m, 10, 1))
                .OrderByDescending(Potency)
                .FirstOrDefault();
            if (best == null) return;
            if (__result == null || Potency(best) >= Potency(__result)) __result = best;
        }

        private static float Potency(Thing t) => t.def.GetStatValueAbstract(StatDefOf.MedicalPotency);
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
                job.targetC = inv.pawn;
        }
    }
}
