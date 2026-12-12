-- 公示/土地类文书改用户籍地址（2026-12-10）
-- 背景：模板 {所在社区}/{所在村}/{所在区}/{所在镇} 原映射到 COMMUNITY/DISTRICT/TOWN，
--       而 COMMUNITY 是现住社区（如陈凤林档案：户籍柳宝村委会、现住海林市开发区社区）。
-- 做法：只改 config_json 中精确占位符的 fieldKey，不动模板正文、不改 COMMUNITY 全局语义。
-- 幂等：fieldKey 已是 HUKOU_* 时 WHERE 不再命中。
BEGIN;

-- 档案_公示文件：{所在社区} COMMUNITY -> HUKOU_COMMUNITY
UPDATE nc_biz_templates t
SET config_json = jsonb_set(
        t.config_json,
        '{fields}',
        COALESCE((
            SELECT jsonb_agg(
                CASE
                    WHEN f->>'placeholder' = '{所在社区}' AND f->>'fieldKey' = 'COMMUNITY'
                        THEN jsonb_set(f, '{fieldKey}', to_jsonb('HUKOU_COMMUNITY'::text))
                    ELSE f
                END)
            FROM jsonb_array_elements(t.config_json->'fields') f
        ), '[]'::jsonb))
WHERE t.name = '档案_公示文件'
  AND jsonb_typeof(t.config_json->'fields') = 'array';

-- 档案_村级土地说明：{所在区}/{所在镇}/{所在村} -> HUKOU_*
UPDATE nc_biz_templates t
SET config_json = jsonb_set(
        t.config_json,
        '{fields}',
        COALESCE((
            SELECT jsonb_agg(
                CASE
                    WHEN f->>'placeholder' = '{所在区}' AND f->>'fieldKey' = 'DISTRICT'
                        THEN jsonb_set(f, '{fieldKey}', to_jsonb('HUKOU_DISTRICT'::text))
                    WHEN f->>'placeholder' = '{所在镇}' AND f->>'fieldKey' = 'TOWN'
                        THEN jsonb_set(f, '{fieldKey}', to_jsonb('HUKOU_TOWN'::text))
                    WHEN f->>'placeholder' = '{所在村}' AND f->>'fieldKey' = 'COMMUNITY'
                        THEN jsonb_set(f, '{fieldKey}', to_jsonb('HUKOU_COMMUNITY'::text))
                    ELSE f
                END)
            FROM jsonb_array_elements(t.config_json->'fields') f
        ), '[]'::jsonb))
WHERE t.name = '档案_村级土地说明'
  AND jsonb_typeof(t.config_json->'fields') = 'array';

-- 档案_无土地证明：{所在村} COMMUNITY -> HUKOU_COMMUNITY
UPDATE nc_biz_templates t
SET config_json = jsonb_set(
        t.config_json,
        '{fields}',
        COALESCE((
            SELECT jsonb_agg(
                CASE
                    WHEN f->>'placeholder' = '{所在村}' AND f->>'fieldKey' = 'COMMUNITY'
                        THEN jsonb_set(f, '{fieldKey}', to_jsonb('HUKOU_COMMUNITY'::text))
                    ELSE f
                END)
            FROM jsonb_array_elements(t.config_json->'fields') f
        ), '[]'::jsonb))
WHERE t.name = '档案_无土地证明'
  AND jsonb_typeof(t.config_json->'fields') = 'array';

COMMIT;
