-- Create the current and next two monthly request cohorts (Asia/Dhaka business month).
DO $$
DECLARE
    month_start DATE;
    month_end DATE;
    suffix TEXT;
    i INTEGER;
BEGIN
    FOR i IN 0..2 LOOP
        month_start := (date_trunc('month', now() AT TIME ZONE 'Asia/Dhaka')
                        + make_interval(months => i))::date;
        month_end := (month_start + interval '1 month')::date;
        suffix := to_char(month_start, 'YYYY_MM');
        EXECUTE format(
            'CREATE TABLE IF NOT EXISTS public.%I PARTITION OF public.sms_requests FOR VALUES FROM (%L) TO (%L)',
            'sms_requests_' || suffix,
            (month_start::timestamp AT TIME ZONE 'Asia/Dhaka')::text,
            (month_end::timestamp AT TIME ZONE 'Asia/Dhaka')::text);
        EXECUTE format(
            'CREATE TABLE IF NOT EXISTS public.%I PARTITION OF public.sms_audit_logs FOR VALUES FROM (%L) TO (%L)',
            'sms_audit_logs_' || suffix,
            (month_start::timestamp AT TIME ZONE 'Asia/Dhaka')::text,
            (month_end::timestamp AT TIME ZONE 'Asia/Dhaka')::text);
    END LOOP;
END $$;

