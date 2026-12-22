CREATE TABLE public.sms_requests (
    id UUID NOT NULL DEFAULT gen_random_uuid(),
    project_environment_id UUID NOT NULL REFERENCES public.project_environments(id),
    external_reference VARCHAR(150),
    correlation_id VARCHAR(100),
    recipient VARCHAR(30) NOT NULL,
    sender_name VARCHAR(50),
    is_masking_sms BOOLEAN NOT NULL,
    status VARCHAR(30) NOT NULL DEFAULT 'Received',
    failure_code VARCHAR(100),
    failure_reason TEXT,
    received_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    queued_at TIMESTAMPTZ,
    queue_job_id TEXT,
    processing_started_at TIMESTAMPTZ,
    completed_at TIMESTAMPTZ,
    PRIMARY KEY (received_at, id),
    UNIQUE (received_at, id, project_environment_id),
    CONSTRAINT ck_sr_status CHECK (status IN
        ('Received','Queued','Processing','Accepted','Failed','Unknown')),
    CONSTRAINT ck_sr_sender CHECK (NOT is_masking_sms OR
        (sender_name IS NOT NULL AND btrim(sender_name) <> '')),
    CONSTRAINT ck_sr_timestamps CHECK (
        (queued_at IS NULL OR queued_at >= received_at) AND
        (processing_started_at IS NULL OR processing_started_at >= received_at) AND
        (completed_at IS NULL OR completed_at >= received_at))
) PARTITION BY RANGE (received_at);

CREATE INDEX ix_sr_id ON public.sms_requests (id);
CREATE INDEX ix_sr_recipient_date ON public.sms_requests (recipient, received_at DESC);
CREATE INDEX ix_sr_environment_date ON public.sms_requests (project_environment_id, received_at DESC);
CREATE INDEX ix_sr_pending_date ON public.sms_requests (received_at)
    WHERE status IN ('Received','Queued','Processing','Unknown');
CREATE INDEX ix_sr_external_reference ON public.sms_requests
    (project_environment_id, external_reference, received_at DESC)
    WHERE external_reference IS NOT NULL;
