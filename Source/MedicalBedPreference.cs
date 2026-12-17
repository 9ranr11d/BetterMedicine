using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace BetterMedicine
{
    // 수술·출산은 의료 침대에서.
    // 바닐라도 "누우러 갈 때"는 의료 침대를 먼저 고르지만(RestUtility.FindBedFor), 이미 일반 침대에 누워(자고) 있으면
    // 의사가 그 자리에서 수술하고(Pawn.CurrentlyUsableForBills 는 침대에 누웠는지만 봄), 출산 의식도 지금 침대를 쓴다
    // (Hediff_Labor.BestBed = CurrentBed() ?? FindPatientBedFor). 그래서:
    // 1) 일반 침대에 누운 환자에게 수술이 잡혔거나 진통 중이고, 쓸 수 있는 의료 침대가 있으면 그리로 옮긴다.
    //    걸을 수 있으면 직접 걸어가고(정착민·노예·죄수, TickRare), 쓰러져 있으면 의사가 옮긴다(수술 침대로 옮기기 일거리).
    // 2) 옮길 수 있는 동안엔 의사가 일반 침대에서 수술을 시작하지 않는다.
    // 3) 출산 의식 버튼이 고르는 침대도 의료 침대를 먼저.
    // 죄수는 바닐라 침대 규칙(IsValidBedFor, 죄수용 침대만)을 그대로 따르므로 죄수용 의료 침대로만 간다.
    // 쓸 수 있는 의료 침대가 없으면(다 찼거나 못 가면) 바닐라 그대로 지금 침대에서 한다.
    public static class MedicalBedPreference
    {
        // 지금 일반 침대에 누운 p 를 옮길 의료 침대. 옮길 필요가 없거나 옮길 수 없으면 null.
        public static Building_Bed BetterBedFor(Pawn p)
        {
            if (p == null || !p.Spawned || !p.RaceProps.Humanlike) return null;
            if (p.Faction != Faction.OfPlayer && !p.IsPrisonerOfColony) return null;
            Building_Bed cur = p.CurrentBed();
            if (cur == null || cur.Medical) return null;

            bool surgery = HealthAIUtility.ShouldHaveSurgeryDoneNow(p);
            bool labor = !surgery && !p.Downed && p.health.hediffSet.InLabor(includePostpartumExhaustion: false);
            if (!surgery && !labor) return null;

            if (p.GetLord() != null) return null;                 // 출산 의식 등 진행 중
            if (p.InMentalState) return null;
            // 의사가 이미 붙잡았으면(수술 중·옮기는 중) 건드리지 않는다
            if (p.Map.reservationManager.IsReservedByAnyoneOf(p, Faction.OfPlayer)) return null;

            Building_Bed bed = RestUtility.FindBedFor(p, p, checkSocialProperness: false, ignoreOtherReservations: false, p.GuestStatus);
            if (bed == null || !bed.Medical || bed == cur) return null;
            return bed;
        }
    }

    // 걸을 수 있는 환자는 직접 의료 침대로 간다(자고 있었으면 깨서 감).
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.TickRare))]
    public static class Patch_Pawn_TickRare_MoveToMedicalBed
    {
        public static void Postfix(Pawn __instance)
        {
            Pawn p = __instance;
            if (!p.Spawned || p.Downed || p.Drafted || p.jobs == null) return;
            if (p.CurJob == null || p.CurJob.playerForced) return;   // 플레이어가 직접 눕힌 자리는 존중
            if (!p.InBed()) return;
            Building_Bed bed = MedicalBedPreference.BetterBedFor(p);
            if (bed == null) return;
            Job job = JobMaker.MakeJob(JobDefOf.LayDown, bed);
            p.jobs.StartJob(job, JobCondition.InterruptForced, null, resumeCurJobAfterwards: false, cancelBusyStances: true);
        }
    }

    // 옮길 의료 침대가 있으면 지금 침대에서 수술을 시작하지 않는다.
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.CurrentlyUsableForBills))]
    public static class Patch_Pawn_CurrentlyUsableForBills
    {
        public static void Postfix(Pawn __instance, ref bool __result)
        {
            if (!__result) return;
            if (MedicalBedPreference.BetterBedFor(__instance) == null) return;
            __result = false;
            JobFailReason.Is("BM_WaitingForMedicalBed".Translate());
        }
    }

    // 쓰러진 채 일반 침대에 누운 수술 환자는 의사가 의료 침대로 옮긴다(바닐라는 침대에 누운 환자를 건너뜀).
    // 일거리의 FindBed 도 FindBedFor 라 의료 침대를 고른다.
    [HarmonyPatch(typeof(WorkGiver_TakeToBedToOperate), nameof(WorkGiver_TakeToBedToOperate.HasJobOnThing))]
    public static class Patch_TakeToBedToOperate_FromNormalBed
    {
        public static void Postfix(Pawn pawn, Thing t, bool forced, ref bool __result)
        {
            if (__result) return;
            if (!(t is Pawn patient) || patient == pawn || !patient.Downed || !patient.RaceProps.IsFlesh) return;
            if (!pawn.CanReserve(patient, 1, -1, null, forced)) return;
            Building_Bed bed = MedicalBedPreference.BetterBedFor(patient);
            if (bed == null || !patient.CanReserve(bed, bed.SleepingSlotsCount)) return;
            __result = true;
        }
    }

    // 출산 의식 버튼: 지금 일반 침대에 누워 있어도 쓸 수 있는 의료 침대가 있으면 그쪽.
    [HarmonyPatch(typeof(Hediff_Labor), "BestBed")]
    public static class Patch_Labor_BestBed
    {
        public static void Postfix(Pawn mother, ref TargetInfo __result)
        {
            Building_Bed cur = mother.CurrentBed();
            if (cur == null || cur.Medical) return;
            Building_Bed med = RestUtility.FindPatientBedFor(mother);
            if (med != null && med.Medical) __result = med;
        }
    }
}
