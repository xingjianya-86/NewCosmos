-- 资产核查“有报告未建档”状态补漏回写（2026-12-01 导入身份联动）
-- 背景：低保/城市低保/低保边缘/特困导入服务只写各自导入台账，不回写资产核查状态；
--       于庆发（核查 252）已导入特困人员/家庭台账，但核查仍为 '1'，工作流一直显示“有报告未建档”。
--       上一份 20261201_asset_check_identity_rebackfill.sql 只查当前库在享档案，
--       未覆盖“仅导入台账、无档案”的人员，故需补跑本脚本。
-- 本脚本：与 PdfVerificationService.BuildIdentityExistsSql 同口径（10 个身份源），
--       把 head_id_card 已具有受保护低收入身份、且 status IN ('0','1') 的核查行升级为 '2'。
--       受保护身份 = 低保（含单人保）/最低生活保障边缘家庭/特困人员；
--       刚性支出困难家庭、其他困难人员不算，保持原状。
-- 幂等：只动 status IN ('0','1')；重复执行 0 行。

UPDATE nc_biz_asset_checks c
SET status = '2',
    updated_at = NOW()
WHERE c.status IN ('0', '1')
  AND c.deleted_at IS NULL
  AND (
       EXISTS (SELECT 1 FROM nc_biz_rural_subsistence_persons  WHERE id_card = c.head_id_card)
    OR EXISTS (SELECT 1 FROM nc_biz_urban_subsistence_persons  WHERE id_card = c.head_id_card)
    OR EXISTS (SELECT 1 FROM nc_biz_low_income_edge_persons    WHERE id_card = c.head_id_card)
    OR EXISTS (SELECT 1 FROM nc_biz_destitute_persons          WHERE id_card = c.head_id_card)
    OR EXISTS (SELECT 1 FROM nc_biz_rural_subsistence_families WHERE applicant_id_card = c.head_id_card)
    OR EXISTS (SELECT 1 FROM nc_biz_urban_subsistence_families WHERE applicant_id_card = c.head_id_card)
    OR EXISTS (SELECT 1 FROM nc_biz_low_income_edge_families   WHERE applicant_id_card = c.head_id_card)
    OR EXISTS (SELECT 1 FROM nc_biz_destitute_families         WHERE applicant_id_card = c.head_id_card)
    OR EXISTS (
        SELECT 1 FROM nc_biz_applications a
        WHERE a.applicant_id_card = c.head_id_card
          AND a.deleted_at IS NULL
          AND a.status IN ('Approved', 'Completed')
          AND a.classification_result = ANY(ARRAY[
              'RuralSubsistence', 'UrbanSubsistence',
              'RuralLowIncomeSingle', 'UrbanLowIncomeSingle',
              'RuralLowIncome', 'UrbanLowIncome',
              'RuralDestituteScattered', 'UrbanDestituteScattered',
              'RuralDestituteCentralized', 'UrbanDestituteCentralized'
          ]::text[])
    )
    OR EXISTS (
        SELECT 1 FROM nc_biz_family_members m
        JOIN nc_biz_applications a ON a.id = m.application_id
        WHERE m.id_card = c.head_id_card
          AND m.deleted_at IS NULL
          AND a.deleted_at IS NULL
          AND a.status IN ('Approved', 'Completed')
          AND a.classification_result = ANY(ARRAY[
              'RuralSubsistence', 'UrbanSubsistence',
              'RuralLowIncomeSingle', 'UrbanLowIncomeSingle',
              'RuralLowIncome', 'UrbanLowIncome',
              'RuralDestituteScattered', 'UrbanDestituteScattered',
              'RuralDestituteCentralized', 'UrbanDestituteCentralized'
          ]::text[])
          AND (m.is_applicant = TRUE OR COALESCE(m.member_category, '') <> 'Support')
    )
  );
