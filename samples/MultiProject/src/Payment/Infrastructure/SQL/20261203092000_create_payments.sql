-- Depends on tickets (version 20261203091000) which sorts first, regardless of directory.
CREATE TABLE payments (
    id           bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    ticket_id    bigint NOT NULL REFERENCES tickets (id),
    amount_cents bigint NOT NULL
);
