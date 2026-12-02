-- 资产核查“有报告未建档”状态补漏回写（2026-12-01）
-- 背景：ApplicationService.CompleteArchiveAsync 于 2026-11-03 起改用窄列元组
--       markLookup 读取 classification_result / applicant_id_card，但 TupleRowMapper
--       在 2026-11-15 前存在“ValueTuple 恒映射为默认值”的 Bug（commit ef1f728 修复）。
--       因此 2026-11-03 ～ 2026-11-15 期间通过「完成归档」的档案，审批后资产核查状态
--       联动被静默跳过（TryMarkAssetChecksIncludedAsync 收到空分类直接 return），
--       核查记录停留在 '0'/'1'，工作流 Tab1「有报告未建档」一直显示已建档人员。
--       实测受影响：app106 王兴久（核查 310/311）、app108 郁有发（核查 201/202）。
-- 本脚本：与 20261024_asset_check_identity_backfill.sql 同口径，把 head_id_card 已存在
--       Approved/Completed 在享档案、且分类属于受保护范围（低保含单人/边缘/特困；
--       不含刚性支出、其他困难）的核查行从 '0'/'1' 升级为 '2'（已建档/已纳入）。
-- 幂等：只动 status IN ('0','1')；重复执行 0 行。
-- 说明：20261024 同脚本已于 2026-11-01 执行，早于本次 Bug 窗口，故需补跑一次。

UPDATE nc_biz_asset_checks c
SET status = '2',
    updated_at = NOW()
WHERE c.status IN ('0', '1')
  AND c.deleted_at IS NULL
  AND EXISTS (
      SELECT 1
      FROM nc_biz_applications a
      WHERE a.applicant_id_card = c.head_id_card
        AND a.deleted_at IS NULL
        AND a.status IN ('Approved', 'Completed')
        AND COALESCE(a.classification_result, '') <> ''
        AND a.classification_result IN (
            'RuralSubsistence', 'UrbanSubsistence',
            'RuralLowIncomeSingle', 'UrbanLowIncomeSingle',
            'RuralLowIncome', 'UrbanLowIncome',
            'RuralDestituteScattered', 'UrbanDestituteScattered',
            'RuralDestituteCentralized', 'UrbanDestituteCentralized'
        )
  );
