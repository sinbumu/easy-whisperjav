import json
import math
import os
from pathlib import Path
import subprocess
import sys


SAMPLE_FPS = 4


def comparison_image(image, cv2):
    gray = cv2.cvtColor(image, cv2.COLOR_BGR2GRAY)
    height, width = gray.shape
    scale = 640 / max(width, height)
    if scale < 1:
        gray = cv2.resize(gray, (max(1, round(width * scale)), max(1, round(height * scale))),
                          interpolation=cv2.INTER_AREA)
    return gray


def nearly_identical(previous, current, cv2):
    # Compare locally so a small subtitle change cannot disappear in a whole-frame average.
    _, similarity = cv2.quality.QualitySSIM_compute(previous, current)
    height, width = similarity.shape
    tiles = cv2.resize(similarity, ((width + 31) // 32, (height + 31) // 32),
                       interpolation=cv2.INTER_AREA)
    return tiles.min() >= 0.995


def recognize(ocr, image, x, y):
    prediction = ocr.predict(image)[0]
    boxes = []
    for text, score, box in zip(prediction["rec_texts"], prediction["rec_scores"],
                                 prediction["rec_boxes"]):
        if score >= 0.5 and text.strip():
            left, top, right, bottom = map(int, box)
            boxes.append((left, top, right, bottom, text.strip()))
    if not boxes:
        return {"text": ""}

    row_height = max(1, min(b[3] - b[1] for b in boxes))
    start_y = min(b[1] for b in boxes)
    boxes.sort(key=lambda b: (round((b[1] - start_y) / row_height), b[0]))
    return {"text": " ".join(b[4] for b in boxes),
            "center": x + (min(b[0] for b in boxes) + max(b[2] for b in boxes)) // 2,
            "top": y + start_y, "bottom": y + max(b[3] for b in boxes)}


def start_ocr(image, x, y, device):
    from paddleocr import PaddleOCR

    options = dict(text_detection_model_name="PP-OCRv5_mobile_det",
                   text_recognition_model_name="PP-OCRv5_mobile_rec", device=device,
                   cpu_threads=4, text_det_limit_type="max", text_det_limit_side_len=1280,
                   use_doc_orientation_classify=False, use_doc_unwarping=False,
                   use_textline_orientation=False)
    if device == "gpu:0":
        import paddle

        if not paddle.is_compiled_with_cuda() or paddle.device.cuda.device_count() < 1:
            raise RuntimeError("PaddlePaddle CUDA or an NVIDIA GPU is unavailable.")
        print(f"Loading PP-OCRv5 mobile models on {paddle.device.cuda.get_device_name(0)} (CUDA).", flush=True)
        ocr = PaddleOCR(**options, enable_mkldnn=False, text_recognition_batch_size=24)
        return ocr, recognize(ocr, image, x, y)

    print("Loading PP-OCRv5 mobile models with oneDNN (first run may download models).", flush=True)
    try:
        ocr = PaddleOCR(**options, enable_mkldnn=True)
        return ocr, recognize(ocr, image, x, y)
    except RuntimeError as error:
        print(f"OCR: oneDNN initialization or first inference failed. Retrying on CPU without oneDNN. {error}",
              flush=True)

    ocr = PaddleOCR(**options, enable_mkldnn=False)
    return ocr, recognize(ocr, image, x, y)


def video_duration(media):
    command = ["ffprobe", "-v", "error", "-select_streams", "v:0",
               "-show_entries", "stream=duration:format=duration", "-of", "json", media]
    try:
        data = json.loads(subprocess.check_output(command, stderr=subprocess.DEVNULL, timeout=10))
    except (OSError, subprocess.SubprocessError, ValueError):
        return 0.0
    for metadata in [*data.get("streams", []), data.get("format", {})]:
        try:
            seconds = float(metadata.get("duration", 0))
        except (TypeError, ValueError):
            continue
        if seconds > 0 and math.isfinite(seconds):
            return seconds
    return 0.0


def main():
    media, output, device, *crop = sys.argv[1:]
    x, y, width, height = map(int, crop)
    duration = video_duration(media)
    print(f"OCR_PROGRESS 0 {duration}", flush=True)
    cache = Path(os.environ["LOCALAPPDATA"]) / "easy-whisperjav" / "ocr" / "models"
    os.environ.setdefault("PADDLE_PDX_CACHE_HOME", str(cache))
    os.environ.setdefault("PADDLE_PDX_DISABLE_MODEL_SOURCE_CHECK", "True")

    import cv2
    import numpy as np

    cv2.setNumThreads(1)
    command = ["ffmpeg", "-nostdin", "-hide_banner", "-loglevel", "error",
               "-i", media, "-map", "0:v:0", "-an", "-sn",
               "-vf", f"fps={SAMPLE_FPS}:start_time=0,crop={width}:{height}:{x}:{y}:exact=1",
               "-f", "rawvideo", "-pix_fmt", "bgr24", "pipe:1"]
    size = width * height * 3
    with subprocess.Popen(command, stdout=subprocess.PIPE) as video:
        try:
            with open(output, "w", encoding="utf-8") as results:
                index = inferred = 0
                last_index = -SAMPLE_FPS
                last_raw = last_comparison = caption = ocr = None
                while raw := video.stdout.read(size):
                    if len(raw) != size:
                        raise RuntimeError("FFmpeg returned an incomplete frame.")
                    if raw != last_raw:
                        image = np.frombuffer(raw, dtype=np.uint8).reshape(height, width, 3)
                        comparison = comparison_image(image, cv2)
                        # VideOCR uses SSIM to skip similar frames before OCR. Anchor comparisons
                        # to the last OCR frame and recheck near-matches at least once per second.
                        if index - last_index >= SAMPLE_FPS or not nearly_identical(last_comparison, comparison, cv2):
                            if ocr is None:
                                ocr, caption = start_ocr(image.copy(), x, y, device)
                            else:
                                caption = recognize(ocr, image.copy(), x, y)
                            last_raw, last_comparison, last_index = raw, comparison, index
                            inferred += 1
                    frame = {"index": index, **caption}
                    results.write(json.dumps(frame, ensure_ascii=False) + "\n")
                    index += 1
                    if index % (2 * SAMPLE_FPS) == 0:
                        print(f"OCR_PROGRESS {index / SAMPLE_FPS} {duration}", flush=True)
        finally:
            if sys.exc_info()[0] is not None:
                video.kill()
        if video.wait() != 0:
            raise RuntimeError("FFmpeg could not decode the video.")
    if index % (2 * SAMPLE_FPS):
        print(f"OCR_PROGRESS {index / SAMPLE_FPS} {duration}", flush=True)
    print(f"Video OCR: {inferred}/{index} frames recognized; {index - inferred} reused.", flush=True)


if __name__ == "__main__":
    main()
