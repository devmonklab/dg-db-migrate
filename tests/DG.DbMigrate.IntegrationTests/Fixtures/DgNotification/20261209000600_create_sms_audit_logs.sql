CREATE TABLE public.sms_audit_logs (
    id UUID NOT NULL DEFAULT gen_random_uuid(),
    request_id UUID NOT NULL,
    request_received_at TIMESTAMPTZ NOT NULL,
    project_environment_id UUID NOT NULL,
    sms_gateway_id UUID NOT NULL REFERENCES public.sms_gateways(id),
    attempt_number INTEGER NOT NULL CHECK (attempt_number > 0),
    status VARCHAR(30) NOT NULL DEFAULT 'Started',
    delivery_status VARCHAR(30) NOT NULL DEFAULT 'NotReported',
    http_status_code INTEGER,
    provider_response_code VARCHAR(100),
    provider_message_id TEXT,
    response_payload JSONB,
    error_code VARCHAR(100),
    error_message TEXT,
    sms_part INTEGER CHECK (sms_part > 0),
    billable_parts INTEGER CHECK (billable_parts >= 0),
    unit_price NUMERIC(10,4) CHECK (unit_price >= 0),
    cost NUMERIC(18,4) CHECK (cost >= 0),
    duration_ms BIGINT CHECK (duration_ms >= 0),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    completed_at TIMESTAMPTZ,
    delivered_at TIMESTAMPTZ,
    PRIMARY KEY (request_received_at, id),
    UNIQUE (request_received_at, request_id, attempt_number),
    CONSTRAINT fk_sal_request FOREIGN KEY
        (request_received_at, request_id, project_environment_id)
        REFERENCES public.sms_requests (received_at, id, project_environment_id),
    CONSTRAINT ck_sal_status CHECK (status IN
        ('Started','Accepted','Rejected','Failed','Unknown')),
    CONSTRAINT ck_sal_delivery CHECK (delivery_status IN
        ('NotReported','Pending','Delivered','Undeliverable','Unknown')),
    CONSTRAINT ck_sal_http CHECK (http_status_code BETWEEN 100 AND 599),
    CONSTRAINT ck_sal_timestamps CHECK (
        created_at >= request_received_at AND
        (completed_at IS NULL OR completed_at >= created_at) AND
        (delivered_at IS NULL OR delivered_at >= created_at))
) PARTITION BY RANGE (request_received_at);

CREATE INDEX ix_sal_gateway_date ON public.sms_audit_logs (sms_gateway_id, created_at DESC);
CREATE INDEX ix_sal_gateway_message ON public.sms_audit_logs (sms_gateway_id, provider_message_id)
    WHERE provider_message_id IS NOT NULL;
CREATE INDEX ix_sal_environment_date ON public.sms_audit_logs (project_environment_id, created_at DESC);
