#include "tri_control.h"
#include "tri_abi3_deploy.h"

static uint32_t elapsed(uint32_t now, uint32_t deadline) {
    return (uint32_t)(now - deadline);
}

int tri_control_init(struct tri_control *control, struct tri_accel_io accel,
                     struct tri_control_clock clock, const struct tri_model_catalog *catalog,
                     uint32_t timeout_ticks) {
    if (!control || !accel.read || !accel.write || !clock.now || !catalog ||
        !catalog->entries || !catalog->count || !timeout_ticks || timeout_ticks >= 0x80000000u)
        return TRI_CONTROL_BAD_ARGUMENT;
    *control = (struct tri_control){0};
    control->accel = accel;
    control->clock = clock;
    control->catalog = catalog;
    control->epoch = 0;
    control->state = TRI_CONTROL_IDLE;
    control->timeout_ticks = timeout_ticks;
    control->deadline = 0;
    return TRI_CONTROL_OK;
}

int tri_control_select(struct tri_control *control, uint32_t model_id,
                       struct tri_model_flash flash, struct tri_model_ddr ddr) {
    struct tri_model_descriptor next;
    int result;
    if (!control) return TRI_CONTROL_BAD_ARGUMENT;

    if (control->state == TRI_CONTROL_RUNNING || control->state == TRI_CONTROL_SWITCHING || control->state == TRI_CONTROL_COMPLETE_HELD)
        return TRI_CONTROL_BUSY;
    /* A timeout/fault may leave DMA or a sticky completion alive. Recovery
       requires a platform drain/reset protocol; selecting is not recovery. */
    if (control->state == TRI_CONTROL_ERROR) return TRI_CONTROL_FAULT;
    if (control->accel.read(control->accel.context, 0x0c) & 2u) return TRI_CONTROL_FAULT;
    if ((control->accel.read(control->accel.context, 0x0c) & 1u) ||
        (control->accel.read(control->accel.context, 0x24) & 1u)) return TRI_CONTROL_BUSY;
    if (model_id == TRI_MODEL_A2 &&
        (control->accel.read(control->accel.context, 0x3c) & 0xffffu) != 0xffffu)
        return TRI_CONTROL_UNSUPPORTED;
    control->state = TRI_CONTROL_SWITCHING;
    result = tri_model_deploy(control->catalog, model_id, flash, ddr, &next);
    if (result != TRI_MODEL_OK) {
        control->state = TRI_CONTROL_ERROR;
        return result == TRI_MODEL_UNSUPPORTED ? TRI_CONTROL_UNSUPPORTED : TRI_CONTROL_FAULT;
    }
    result=tri_abi3_prepare(&next,ddr);
    if(result){control->state=TRI_CONTROL_ERROR;return TRI_CONTROL_FAULT;}
    control->model = next;
    control->job.weights = next.segments[0].ddr_address;
    control->job.biases = next.segments[1].ddr_address;
    control->job.microcode = next.segments[2].ddr_address;
    control->job.parameters = next.segments[3].ddr_address;
    control->job.scratch = 0x04000000u;
    control->job.operation_count = next.operation_count;
    control->job.style_id = next.style_id;
    control->job.tensor_offset = next.tensor_offset;
    control->job.postprocess = next.postprocess;
    ++control->epoch;
    control->state = TRI_CONTROL_IDLE;
    return TRI_CONTROL_OK;
}

int tri_control_start(struct tri_control *control, uint32_t source_id, uint32_t input,
                      uint32_t result) {
    int rc;
    if (!control || control->state != TRI_CONTROL_IDLE || control->model.version == 0)
        return TRI_CONTROL_BAD_ARGUMENT;
    /* ABI3 model2 is one complete22-operator frame; no CPU image phase. */
    if(control->model.model_id==TRI_MODEL_A2 &&
       (control->model.operation_count!=22 || result<0x02800000u || result>0x02c00000u || ((result-0x02800000u)%0x200000u)))return TRI_CONTROL_FAULT;
    control->job.input = input;
    control->job.result = result;
    control->job.source_id = source_id;
    control->job.epoch = control->epoch;
    /* Publish the complete ticket/state before a start write can raise IRQ.
       The foreground caller also masks IRQ around this short submission. */
    control->deadline = control->clock.now(control->clock.context) + control->timeout_ticks;
    control->state = TRI_CONTROL_RUNNING;
    rc = tri_accel_start(control->accel, &control->job);
    if (rc != TRI_ACCEL_OK) {
        control->state = rc == TRI_ACCEL_BUSY ? TRI_CONTROL_IDLE : TRI_CONTROL_ERROR;
        return rc == TRI_ACCEL_BUSY ? TRI_CONTROL_BUSY : TRI_CONTROL_FAULT;
    }
    return TRI_CONTROL_OK;
}

int tri_control_collect(struct tri_control *control, struct tri_accel_completion *completion) {
    int rc;
    if (!control || !completion || control->state != TRI_CONTROL_RUNNING)
        return TRI_CONTROL_BAD_ARGUMENT;
    rc = tri_accel_collect(control->accel, &control->job, completion);
    if (rc == TRI_ACCEL_NOT_DONE) {
        if (tri_control_expired(control)) {
            control->state = TRI_CONTROL_ERROR;
            return TRI_CONTROL_TIMEOUT;
        }
        return TRI_CONTROL_BUSY;
    }
    if (rc == TRI_ACCEL_STALE) {
        control->state = TRI_CONTROL_ERROR;
        return TRI_CONTROL_STALE;
    }
    control->state = rc == TRI_ACCEL_OK ? TRI_CONTROL_COMPLETE_HELD : TRI_CONTROL_ERROR;
    return rc == TRI_ACCEL_OK ? TRI_CONTROL_OK : TRI_CONTROL_FAULT;
}

int tri_control_expired(const struct tri_control *control) {
    if (!control || control->state != TRI_CONTROL_RUNNING) return 0;
    return elapsed(control->clock.now(control->clock.context), control->deadline) < 0x80000000u;
}

uint32_t tri_control_status(const struct tri_control *control) {
    return control ? control->state : TRI_CONTROL_ERROR;
}

int tri_control_switch_window(const struct tri_control *control, uint32_t mailbox_state) {
    return control && control->state == TRI_CONTROL_IDLE && mailbox_state <= 1u;
}
