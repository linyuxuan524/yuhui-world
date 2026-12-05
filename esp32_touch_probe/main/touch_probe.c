#include <inttypes.h>
#include <stdio.h>
#include <stdbool.h>
#include <string.h>
#include "esp_err.h"
#include "esp_log.h"
#include "freertos/FreeRTOS.h"
#include "freertos/queue.h"
#include "freertos/task.h"
#include "driver/uart.h"
#include "usb/usb_host.h"
#include "usb/hid_host.h"

#define TOUCH_VID 0x222A
#define TOUCH_PID 0x0001
#define RAW_REPORT_CAPACITY 512
#define DESC_LINE_BYTES 24

static const char *TAG = "touch_probe";
static QueueHandle_t hid_events;

#define J7_UART_NUM UART_NUM_1
#define J7_TX_GPIO 17
#define J7_RX_GPIO 18
#define MOSAIC_RADIUS 220u
#define MOSAIC_BLOCK_LOG2 4u
#define MOSAIC_STRENGTH 255u

static volatile bool j7_ready;

static uint8_t touch_crc8(const uint8_t *data, size_t length)
{
    uint8_t crc = 0;
    for (size_t i = 0; i < length; ++i) {
        crc ^= data[i];
        for (unsigned bit = 0; bit < 8; ++bit)
            crc = (uint8_t)((crc & 0x80u) ? (crc << 1) ^ 0x07u : crc << 1);
    }
    return crc;
}

static void j7_send_touch(bool active, uint16_t raw_x, uint16_t raw_y)
{
    if (!j7_ready) return;
    const uint16_t x = (uint16_t)(((uint32_t)raw_x * 1919u + 8192u) / 16384u);
    const uint16_t y = (uint16_t)(((uint32_t)raw_y * 1079u + 8192u) / 16384u);
    uint8_t frame[12] = {
        0xA5, 0x5A, 0x01, active ? 0x01 : 0x00,
        (uint8_t)x, (uint8_t)(x >> 8), (uint8_t)y, (uint8_t)(y >> 8),
        MOSAIC_RADIUS, MOSAIC_BLOCK_LOG2, MOSAIC_STRENGTH, 0
    };
    frame[11] = touch_crc8(&frame[2], 9);
    uart_write_bytes(J7_UART_NUM, (const char *)frame, sizeof(frame));
}

static void print_touch_report(const uint8_t *data, size_t length)
{
    /* The panel's Report ID 5 is the single-contact mouse-compatible report.
     * Its first byte after the ID contains button state, followed by 16-bit
     * little-endian logical X/Y values with a 0..16384 range. */
    if (length < 6 || data[0] != 0x05) return;

    const uint8_t buttons = data[1];
    const uint16_t x = (uint16_t)data[2] | ((uint16_t)data[3] << 8);
    const uint16_t y = (uint16_t)data[4] | ((uint16_t)data[5] << 8);
    const unsigned x_norm = ((unsigned)x * 1000u + 8192u) / 16384u;
    const unsigned y_norm = ((unsigned)y * 1000u + 8192u) / 16384u;
    printf("TOUCH_REPORT id=5 buttons=%u active=%u x_raw=%u y_raw=%u x_norm=%u y_norm=%u\n",
           buttons, buttons != 0u, x, y, x_norm, y_norm);
    j7_send_touch(buttons != 0u, x, y);
    fflush(stdout);
}

static void j7_probe_task(void *arg)
{
    (void)arg;
    const uart_config_t config = {
        .baud_rate = 115200,
        .data_bits = UART_DATA_8_BITS,
        .parity = UART_PARITY_DISABLE,
        .stop_bits = UART_STOP_BITS_1,
        .flow_ctrl = UART_HW_FLOWCTRL_DISABLE,
        .source_clk = UART_SCLK_DEFAULT,
    };
    ESP_ERROR_CHECK(uart_driver_install(J7_UART_NUM, 1024, 0, 0, NULL, 0));
    ESP_ERROR_CHECK(uart_param_config(J7_UART_NUM, &config));
    ESP_ERROR_CHECK(uart_set_pin(J7_UART_NUM, J7_TX_GPIO, J7_RX_GPIO,
                                 UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE));
    j7_ready = true;
    vTaskDelay(pdMS_TO_TICKS(1000));
    uart_write_bytes(J7_UART_NUM, "s", 1);
    printf("J7_PROBE_SENT status=s tx=%d rx=%d baud=115200\n", J7_TX_GPIO, J7_RX_GPIO);
    fflush(stdout);

    for (;;) {
        uint8_t data[64];
        const int length = uart_read_bytes(J7_UART_NUM, data, sizeof(data), pdMS_TO_TICKS(100));
        if (length > 0) {
            printf("J7_RX len=%d data=", length);
            for (int i = 0; i < length; ++i) printf("%02X", data[i]);
            putchar('\n');
            fflush(stdout);
        }
    }
}

typedef struct {
    hid_host_device_handle_t handle;
    hid_host_driver_event_t event;
} hid_event_t;

static void print_report_descriptor(hid_host_device_handle_t handle, uint8_t iface_num)
{
    size_t length = 0;
    uint8_t *descriptor = hid_host_get_report_descriptor(handle, &length);
    if (descriptor == NULL || length == 0) {
        printf("REPORT_DESC iface=%u unavailable\n", iface_num);
        return;
    }

    printf("REPORT_DESC iface=%u len=%u\n", iface_num, (unsigned)length);
    for (size_t offset = 0; offset < length; offset += DESC_LINE_BYTES) {
        size_t count = length - offset;
        if (count > DESC_LINE_BYTES) count = DESC_LINE_BYTES;
        printf("DESC iface=%u off=%04u data=", iface_num, (unsigned)offset);
        for (size_t i = 0; i < count; ++i) printf("%02X", descriptor[offset + i]);
        putchar('\n');
    }
    fflush(stdout);
}

static void hid_interface_callback(hid_host_device_handle_t handle,
                                   const hid_host_interface_event_t event,
                                   void *arg)
{
    (void)arg;
    hid_host_dev_params_t params;
    esp_err_t err = hid_host_device_get_params(handle, &params);
    if (err != ESP_OK) {
        printf("HID_PARAM_ERROR err=%s\n", esp_err_to_name(err));
        return;
    }

    if (event == HID_HOST_INTERFACE_EVENT_INPUT_REPORT) {
        uint8_t data[RAW_REPORT_CAPACITY];
        size_t length = 0;
        err = hid_host_device_get_raw_input_report_data(handle, data, sizeof(data), &length);
        if (err != ESP_OK) {
            printf("REPORT_ERROR iface=%u err=%s\n", params.iface_num, esp_err_to_name(err));
            return;
        }

        printf("HID_RAW iface=%u proto=%u len=%u data=", params.iface_num,
               params.proto, (unsigned)length);
        for (size_t i = 0; i < length; ++i) printf("%02X", data[i]);
        putchar('\n');
        print_touch_report(data, length);
        fflush(stdout);
    } else if (event == HID_HOST_INTERFACE_EVENT_TRANSFER_ERROR) {
        printf("HID_TRANSFER_ERROR iface=%u\n", params.iface_num);
        fflush(stdout);
    } else if (event == HID_HOST_INTERFACE_EVENT_DISCONNECTED) {
        printf("HID_DISCONNECTED iface=%u\n", params.iface_num);
        fflush(stdout);
        ESP_ERROR_CHECK(hid_host_device_close(handle));
    }
}

static void hid_driver_callback(hid_host_device_handle_t handle,
                                const hid_host_driver_event_t event,
                                void *arg)
{
    (void)arg;
    const hid_event_t queued = {.handle = handle, .event = event};
    if (hid_events != NULL && xQueueSend(hid_events, &queued, 0) != pdTRUE) {
        ESP_LOGW(TAG, "HID event queue full");
    }
}

static void usb_library_task(void *arg)
{
    TaskHandle_t app_task = (TaskHandle_t)arg;
    const usb_host_config_t config = {
        .skip_phy_setup = false,
        .intr_flags = ESP_INTR_FLAG_LEVEL1,
    };
    ESP_ERROR_CHECK(usb_host_install(&config));
    xTaskNotifyGive(app_task);

    for (;;) {
        uint32_t flags = 0;
        ESP_ERROR_CHECK(usb_host_lib_handle_events(portMAX_DELAY, &flags));
        if (flags & USB_HOST_LIB_EVENT_FLAGS_NO_CLIENTS) {
            ESP_ERROR_CHECK(usb_host_device_free_all());
            break;
        }
    }

    ESP_ERROR_CHECK(usb_host_uninstall());
    vTaskDelete(NULL);
}

static void open_touch_interface(hid_host_device_handle_t handle)
{
    hid_host_dev_info_t info;
    hid_host_dev_params_t params;
    ESP_ERROR_CHECK(hid_host_get_device_info(handle, &info));
    ESP_ERROR_CHECK(hid_host_device_get_params(handle, &params));

    printf("HID_CONNECTED vid=%04X pid=%04X addr=%u iface=%u subclass=%u proto=%u\n",
           info.VID, info.PID, params.addr, params.iface_num, params.sub_class, params.proto);
    fflush(stdout);

    if (info.VID != TOUCH_VID || info.PID != TOUCH_PID) {
        printf("HID_IGNORED expected=%04X:%04X\n", TOUCH_VID, TOUCH_PID);
        return;
    }

    const hid_host_device_config_t config = {
        .callback = hid_interface_callback,
        .callback_arg = NULL,
    };
    ESP_ERROR_CHECK(hid_host_device_open(handle, &config));
    print_report_descriptor(handle, params.iface_num);
    ESP_ERROR_CHECK(hid_host_device_start(handle));
    printf("HID_STARTED iface=%u; touch the panel with one finger\n", params.iface_num);
    fflush(stdout);
}

void app_main(void)
{
    printf("TOUCH_PROBE_BUILD idf=5.5.2 expected_vid=%04X expected_pid=%04X console=CH343_UART0\n",
           TOUCH_VID, TOUCH_PID);
    fflush(stdout);

    hid_events = xQueueCreate(8, sizeof(hid_event_t));
    configASSERT(hid_events != NULL);

    BaseType_t created = xTaskCreate(usb_library_task, "usb_events", 4096,
                                     xTaskGetCurrentTaskHandle(), 2, NULL);
    configASSERT(created == pdPASS);
    ulTaskNotifyTake(pdTRUE, pdMS_TO_TICKS(5000));

    const hid_host_driver_config_t config = {
        .create_background_task = true,
        .task_priority = 5,
        .stack_size = 6144,
        .core_id = 0,
        .callback = hid_driver_callback,
        .callback_arg = NULL,
    };
    ESP_ERROR_CHECK(hid_host_install(&config));
    printf("USB_HOST_READY; waiting for ILITEK HID device\n");
    fflush(stdout);

    BaseType_t j7_created = xTaskCreate(j7_probe_task, "j7_probe", 3072,
                                        NULL, 4, NULL);
    configASSERT(j7_created == pdPASS);

    for (;;) {
        hid_event_t event;
        if (xQueueReceive(hid_events, &event, portMAX_DELAY) == pdTRUE &&
            event.event == HID_HOST_DRIVER_EVENT_CONNECTED) {
            open_touch_interface(event.handle);
        }
    }
}
