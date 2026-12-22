CREATE TABLE public.sms_usage_daily (
    usage_date DATE NOT NULL,
    project_environment_id UUID NOT NULL REFERENCES public.project_environments(id),
    sms_gateway_id UUID NOT NULL REFERENCES public.sms_gateways(id),
    is_masking_sms BOOLEAN NOT NULL,
    attempt_count BIGINT NOT NULL DEFAULT 0 CHECK (attempt_count >= 0),
    accepted_count BIGINT NOT NULL DEFAULT 0 CHECK (accepted_count >= 0),
    failed_count BIGINT NOT NULL DEFAULT 0 CHECK (failed_count >= 0),
    unknown_count BIGINT NOT NULL DEFAULT 0 CHECK (unknown_count >= 0),
    pending_count BIGINT NOT NULL DEFAULT 0 CHECK (pending_count >= 0),
    delivered_count BIGINT NOT NULL DEFAULT 0 CHECK (delivered_count >= 0),
    total_parts BIGINT NOT NULL DEFAULT 0 CHECK (total_parts >= 0),
    billable_parts BIGINT NOT NULL DEFAULT 0 CHECK (billable_parts >= 0),
    unpriced_attempt_count BIGINT NOT NULL DEFAULT 0 CHECK (unpriced_attempt_count >= 0),
    total_cost NUMERIC(20,4) NOT NULL DEFAULT 0 CHECK (total_cost >= 0),
    unknown_billable_parts_count BIGINT NOT NULL DEFAULT 0 CHECK (unknown_billable_parts_count >= 0),
    primary_attempt_count BIGINT NOT NULL DEFAULT 0 CHECK (primary_attempt_count >= 0),
    fallback_attempt_count BIGINT NOT NULL DEFAULT 0 CHECK (fallback_attempt_count >= 0),
    timed_attempt_count BIGINT NOT NULL DEFAULT 0 CHECK (timed_attempt_count >= 0),
    total_duration_ms BIGINT NOT NULL DEFAULT 0 CHECK (total_duration_ms >= 0),
    max_duration_ms BIGINT CHECK (max_duration_ms >= 0),
    timeout_count BIGINT NOT NULL DEFAULT 0 CHECK (timeout_count >= 0),
    refreshed_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (usage_date, project_environment_id, sms_gateway_id, is_masking_sms),
    CONSTRAINT ck_sud_counts CHECK (
        attempt_count = accepted_count + failed_count + unknown_count + pending_count
        AND delivered_count <= accepted_count
        AND unpriced_attempt_count <= attempt_count
        AND unknown_billable_parts_count <= attempt_count
        AND primary_attempt_count + fallback_attempt_count = attempt_count
        AND timed_attempt_count <= attempt_count
        AND timeout_count <= attempt_count
        AND ((timed_attempt_count = 0 AND total_duration_ms = 0 AND max_duration_ms IS NULL)
          OR (timed_attempt_count > 0 AND max_duration_ms IS NOT NULL
              AND max_duration_ms <= total_duration_ms)))
);

CREATE INDEX ix_sud_environment_date ON public.sms_usage_daily (project_environment_id, usage_date DESC);
CREATE INDEX ix_sud_gateway_date ON public.sms_usage_daily (sms_gateway_id, usage_date DESC);
