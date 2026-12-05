import argparse
import base64
import json
import os
import sys
import threading
import time

from gesture_classifier import classify_hand


def emit(message_type, **values):
    message = {"type": message_type}
    message.update(values)
    print(json.dumps(message, ensure_ascii=True, separators=(",", ":")), flush=True)


def monitor_stop(stop_event):
    try:
        for line in sys.stdin:
            if line.strip().upper() == "STOP":
                stop_event.set()
                return
        stop_event.set()
    except (OSError, ValueError):
        stop_event.set()


def run(device, model_path):
    try:
        import cv2
        import mediapipe as mp
        from mediapipe.tasks import python
        from mediapipe.tasks.python import vision
    except Exception as error:
        emit("error", message="视觉环境未安装：" + str(error))
        return 2

    if not os.path.isfile(model_path):
        emit("error", message="缺少本地手部模型文件：" + model_path)
        return 2

    capture = cv2.VideoCapture(device, cv2.CAP_DSHOW)
    if not capture.isOpened():
        capture.release()
        capture = cv2.VideoCapture(device)
    if not capture.isOpened():
        capture.release()
        emit("error", message="无法打开电脑摄像头 " + str(device) + "，请检查权限或选择其它编号。")
        return 3

    capture.set(cv2.CAP_PROP_FRAME_WIDTH, 640)
    capture.set(cv2.CAP_PROP_FRAME_HEIGHT, 480)
    capture.set(cv2.CAP_PROP_BUFFERSIZE, 1)

    stop_event = threading.Event()
    threading.Thread(target=monitor_stop, args=(stop_event,), daemon=True).start()
    options = vision.HandLandmarkerOptions(
        base_options=python.BaseOptions(model_asset_path=model_path),
        running_mode=vision.RunningMode.VIDEO,
        num_hands=2,
        min_hand_detection_confidence=0.65,
        min_hand_presence_confidence=0.60,
        min_tracking_confidence=0.60,
    )

    previous_timestamp = -1
    next_frame_time = time.monotonic()
    preview_at = 0.0
    failures = 0
    try:
        with vision.HandLandmarker.create_from_options(options) as landmarker:
            emit("ready", camera=device)
            while not stop_event.is_set():
                ok, frame = capture.read()
                captured_utc_ms = int(time.time() * 1000)
                if not ok:
                    failures += 1
                    if failures >= 10:
                        raise RuntimeError("摄像头连续未返回画面，请重新连接摄像头。")
                    stop_event.wait(0.15)
                    continue
                failures = 0
                frame = cv2.flip(frame, 1)

                rgb = cv2.cvtColor(frame, cv2.COLOR_BGR2RGB)
                image = mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb)
                timestamp = max(previous_timestamp + 1, int(time.monotonic() * 1000))
                previous_timestamp = timestamp
                result = landmarker.detect_for_video(image, timestamp)
                pose = None
                if len(result.hand_world_landmarks) == 1:
                    points = result.hand_landmarks[0]
                    xs, ys = [p.x for p in points], [p.y for p in points]
                    if min(xs) > 0.01 and max(xs) < 0.99 and min(ys) > 0.01 and max(ys) < 0.99 and max(ys) - min(ys) > 0.18:
                        pose = classify_hand(result.hand_world_landmarks[0])
                label = pose or ("unknown" if result.hand_landmarks else "none")
                emit("pose", pose=label, timestamp=timestamp, utc_ms=captured_utc_ms)
                if time.monotonic() - preview_at >= 0.15:
                    preview_at = time.monotonic()
                    for points in result.hand_landmarks:
                        for point in points:
                            cv2.circle(frame, (int(point.x * frame.shape[1]), int(point.y * frame.shape[0])), 3, (0, 240, 200), -1)
                    cv2.putText(frame, pose or "none / ambiguous", (12, 30), cv2.FONT_HERSHEY_SIMPLEX, 0.8, (0, 240, 200), 2)
                    small = cv2.resize(frame, (480, 360))
                    encoded, jpeg = cv2.imencode(".jpg", small, [cv2.IMWRITE_JPEG_QUALITY, 65])
                    if encoded:
                        emit("preview", jpeg=base64.b64encode(jpeg).decode("ascii"))

                next_frame_time += 1.0 / 15.0
                delay = next_frame_time - time.monotonic()
                if delay > 0:
                    stop_event.wait(delay)
                elif delay < -0.5:
                    next_frame_time = time.monotonic()
    except Exception as error:
        emit("error", message="手势识别停止：" + str(error))
        return 4
    finally:
        capture.release()
    emit("stopped")
    return 0


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--device", type=int, default=0)
    parser.add_argument("--model", required=True)
    args = parser.parse_args()
    return run(args.device, os.path.abspath(args.model))


if __name__ == "__main__":
    sys.exit(main())
