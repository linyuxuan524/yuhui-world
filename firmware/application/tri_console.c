#include "tri_console.h"
#include "tri_control.h"

struct line {
    char data[352];
    uint32_t length;
};

static void character(struct line *line, char value) {
    if (line->length < sizeof(line->data)) line->data[line->length] = value;
    ++line->length;
}

static void string(struct line *line, const char *value) {
    while (*value) character(line, *value++);
}

static void decimal(struct line *line, uint32_t value) {
    char digits[10];
    uint32_t count = 0;
    do {
        digits[count++] = (char)('0' + value % 10u);
        value /= 10u;
    } while (value);
    while (count) character(line, digits[--count]);
}

static void hex(struct line *line, uint32_t value) {
    static const char digits[] = "0123456789abcdef";
    int shift;
    string(line, "0x");
    for (shift = 28; shift >= 0; shift -= 4)
        character(line, digits[(value >> shift) & 15u]);
}

static void model_number(struct line *line, uint32_t model) {
    if (model == TRI_CONSOLE_NO_MODEL) string(line, "none");
    else decimal(line, model);
}

/* All or nothing: pressure must not produce truncated or interleaved lines. */
static int enqueue(struct tri_console *console, struct line *line) {
    uint32_t i;
    string(line, "\r\n");
    if (line->length > sizeof(line->data) ||
        line->length > TRI_CONSOLE_TX_CAPACITY - console->count) {
        if (console->dropped_lines != UINT32_MAX) ++console->dropped_lines;
        return 0;
    }
    for (i = 0; i < line->length; ++i)
        console->tx[(console->head + console->count + i) % TRI_CONSOLE_TX_CAPACITY] = line->data[i];
    console->count += line->length;
    return 1;
}

static void message(struct tri_console *console, const char *text) {
    struct line line;
    line.length = 0;
    string(&line, text);
    (void)enqueue(console, &line);
}

void tri_console_message(struct tri_console *c,const char*s){message(c,s);}
void tri_console_metrics(struct tri_console *console, const struct tri_console_metrics *m) {
    struct line line;
    line.length = 0;
    if (TRI_CONSOLE_TX_CAPACITY - console->count < sizeof(line.data) + 64u) {
        if (console->dropped_lines != UINT32_MAX) ++console->dropped_lines;
        return;
    }
    string(&line, "METRIC v=1 cap="); decimal(&line, m->captured);
    string(&line, " proc="); decimal(&line, m->processed);
    string(&line, " pub="); decimal(&line, m->published);
    string(&line, " hdmi="); decimal(&line, m->hdmi);
    string(&line, " fps="); hex(&line, m->fps);
    string(&line, " secs="); decimal(&line, m->seconds);
    string(&line, " sel="); decimal(&line, m->selected);
    string(&line, " bad="); decimal(&line, m->invalid);
    string(&line, " noslot="); decimal(&line, m->no_slot);
    string(&line, " state="); hex(&line, m->state);
    string(&line, " cam="); decimal(&line, m->camera);
    string(&line, " disp="); decimal(&line, m->display);
    string(&line, " cycles="); decimal(&line, m->cycles);
    string(&line, " view="); decimal(&line, m->view);
    (void)enqueue(console, &line);
}


void tri_console_init(struct tri_console *console) {
    console->head = 0;
    console->count = 0;
    console->dropped_lines = 0;
}

int tri_console_take_tx(struct tri_console *console, unsigned char *byte) {
    if (!console->count) return 0;
    *byte = (unsigned char)console->tx[console->head];
    console->head = (console->head + 1u) % TRI_CONSOLE_TX_CAPACITY;
    --console->count;
    return 1;
}

static int request_model(struct tri_console *console, uint32_t model,
                         const struct tri_console_status *status, int from_key) {
    struct line line;
    line.length = 0;
    if (status->phase == 255u || status->state == TRI_CONTROL_ERROR) {
        message(console, from_key ? "KEY ERR fault" : "ERR fault");
    } else if (status->pending != TRI_CONSOLE_NO_MODEL) {
        message(console, from_key ? "KEY ERR busy" : "ERR busy");
    } else {
        string(&line, from_key ? "KEY ACK model=" : "ACK model=");
        decimal(&line, model);
        if (enqueue(console, &line) || from_key) return (int)model;
    }
    return TRI_CONSOLE_NO_REQUEST;
}

int tri_console_key(struct tri_console *console, const struct tri_console_status *status) {
    if (status->model > 2u) {
        message(console, "KEY ERR model");
        return TRI_CONSOLE_NO_REQUEST;
    }
    return request_model(console, (status->model + 1u) % 3u, status, 1);
}

void tri_console_key_capability(struct tri_console *console, uint32_t available) {
    message(console, available ? "KEY available=1 short=model long=view" : "KEY available=0 legacy_view_only");
}

int tri_console_receive(struct tri_console *console, unsigned char command,
                        const struct tri_console_status *status) {
    struct line line;
    line.length = 0;
    if (command == '\r' || command == '\n' || command == ' ' || command == '\t')
        return TRI_CONSOLE_NO_REQUEST;
    if (command == '?' || command == 's' || command == 'S') {
        /* Leave space for a completion/error event and avoid formatting work
         * when a slow reader floods us with queries. */
        if (TRI_CONSOLE_TX_CAPACITY - console->count < sizeof(line.data) + 64u) {
            if (console->dropped_lines != UINT32_MAX) ++console->dropped_lines;
            return TRI_CONSOLE_NO_REQUEST;
        }
        string(&line, "STATUS phase="); decimal(&line, status->phase);
        string(&line, " state="); decimal(&line, status->state);
        string(&line, " model="); model_number(&line, status->model);
        string(&line, " epoch="); decimal(&line, status->epoch);
        string(&line, " pending="); model_number(&line, status->pending);
        string(&line, " source="); decimal(&line, status->source);
        string(&line, " frames="); decimal(&line, status->frames);
        string(&line, " error="); hex(&line, status->error);
        string(&line, " cfg="); decimal(&line,status->config_id);
        string(&line," map_crc=");hex(&line,status->map_crc);
        string(&line, " tx_dropped="); decimal(&line, console->dropped_lines);
        (void)enqueue(console, &line);
    } else if (command == 'h' || command == 'H') {
        message(console, "HELP protocol=3 commands=0:ink,1:grid80,2:a2,s:status,h:help,p:preview,e:effect,v:preview_status grid_map=1 map_bytes=160 ink_tone=1 tone_bytes=256 a2_params=1 a2_bytes=196 telemetry=1 display_ack=0 comic_clean=1");
    } else if (command == '0' || command == '1' || command == '2') {
        return request_model(console, (uint32_t)(command - '0'), status, 0);
    } else {
        string(&line, "ERR command byte="); hex(&line, command);
        (void)enqueue(console, &line);
    }
    return TRI_CONSOLE_NO_REQUEST;
}

static void model_event(struct tri_console *console, const char *name,
                        uint32_t model, uint32_t epoch) {
    struct line line;
    line.length = 0;
    string(&line, name); decimal(&line, model);
    string(&line, " epoch="); decimal(&line, epoch);
    (void)enqueue(console, &line);
}

void tri_console_ready(struct tri_console *console, uint32_t model, uint32_t epoch) {
    model_event(console, "READY protocol=3 model=", model, epoch);
}

void tri_console_deployed(struct tri_console *console, uint32_t model, uint32_t epoch) {
    model_event(console, "DEPLOYED model=", model, epoch);
}

void tri_console_switch_error(struct tri_console *console, uint32_t model, int32_t code) {
    struct line line;
    line.length = 0;
    string(&line, "ERR switch model="); decimal(&line, model);
    string(&line, " code=");
    if (code < 0) character(&line, '-');
    decimal(&line, code < 0 ? 0u - (uint32_t)code : (uint32_t)code);
    (void)enqueue(console, &line);
}

void tri_console_fault(struct tri_console *console, uint32_t error) {
    struct line line;
    line.length = 0;
    string(&line, "FAULT error="); hex(&line, error);
    (void)enqueue(console, &line);
}

void tri_console_preview(struct tri_console *console,const struct tri_preview_status *s) {
    struct line line;line.length=0;
    string(&line,"PREVIEW request=");decimal(&line,s->view&1u);
    string(&line," active=");decimal(&line,(s->view>>1)&1u);
    string(&line," shown=");decimal(&line,(s->view>>2)&1u);
    string(&line," desired=");decimal(&line,s->desired);
    string(&line," loaded=");decimal(&line,s->loaded);
    string(&line," source=");decimal(&line,s->source);
    string(&line," displayed=");decimal(&line,s->display_frames);
    string(&line," captures=");decimal(&line,s->captures);
    string(&line," starts=");decimal(&line,s->nn_starts);
    string(&line," results=");decimal(&line,s->nn_frames);
    string(&line," processed=");decimal(&line,s->processes);
    string(&line," invalid=");decimal(&line,s->invalid);
    string(&line," error=");hex(&line,s->error);
    string(&line," hold=");decimal(&line,s->hold);
    string(&line," isp=");decimal(&line,s->profile);
    string(&line," generation=");decimal(&line,s->generation);
    (void)enqueue(console,&line);
}

void tri_console_trace_word(struct tri_console *console,uint32_t index,uint32_t value){
    struct line line;line.length=0;
    string(&line,"SWTRACE i=");decimal(&line,index);
    string(&line," v=");hex(&line,value);(void)enqueue(console,&line);
}

int tri_console_trace_ready(struct tri_console *console,uint32_t seq,uint32_t model,uint32_t epoch,uint32_t source){
 struct line line;line.length=0;
 string(&line,"SWREADY seq=");decimal(&line,seq);
 string(&line," model=");decimal(&line,model);
 string(&line," epoch=");decimal(&line,epoch);
 string(&line," source=");decimal(&line,source);
 return enqueue(console,&line);
}
