#ifndef TRI_CONTROL_H
#define TRI_CONTROL_H

#include <stdint.h>
#include "tri_accel_driver.h"
#include "tri_model_runtime.h"

#ifdef __cplusplus
extern "C" {
#endif

enum tri_control_result {
    TRI_CONTROL_OK = 0,
    TRI_CONTROL_BAD_ARGUMENT = -40,
    TRI_CONTROL_BUSY = -41,
    TRI_CONTROL_UNSUPPORTED = -42,
    TRI_CONTROL_TIMEOUT = -43,
    TRI_CONTROL_STALE = -44,
    TRI_CONTROL_FAULT = -45,
};

enum tri_control_state {
    TRI_CONTROL_IDLE = 0,
    TRI_CONTROL_RUNNING = 1,
    TRI_CONTROL_SWITCHING = 2,
    TRI_CONTROL_ERROR = 3,
    TRI_CONTROL_COMPLETE_HELD = 4,
};

struct tri_control_clock {
    void *context;
    uint32_t (*now)(void *context);
};

struct tri_control {
    struct tri_accel_io accel;
    struct tri_control_clock clock;
    const struct tri_model_catalog *catalog;
    struct tri_model_descriptor model;
    struct tri_accel_job job;
    uint32_t epoch;
    uint32_t state;
    uint32_t timeout_ticks;
    uint32_t deadline;
};

int tri_control_init(struct tri_control *control, struct tri_accel_io accel,
                     struct tri_control_clock clock, const struct tri_model_catalog *catalog,
                     uint32_t timeout_ticks);
int tri_control_select(struct tri_control *control, uint32_t model_id,
                       struct tri_model_flash flash, struct tri_model_ddr ddr);
int tri_control_start(struct tri_control *control, uint32_t source_id, uint32_t input,
                      uint32_t result);
int tri_control_collect(struct tri_control *control, struct tri_accel_completion *completion);
int tri_control_expired(const struct tri_control *control);
/* Frame mailbox IDLE(0) and READY(1) are safe deployment windows when the
 * accelerator is idle. READY owns a queued frame but has not started it. */
int tri_control_switch_window(const struct tri_control *control, uint32_t mailbox_state);
uint32_t tri_control_status(const struct tri_control *control);

#ifdef __cplusplus
}
#endif
#endif
