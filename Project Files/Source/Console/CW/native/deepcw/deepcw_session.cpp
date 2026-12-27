/**
 * Background DeepCW session for the Win32 Morse pane.
 * The Qt window does this inside DeepcwMorseWindow. The engine is the same.
 */

#include "deepcw_session.h"

#include "deepcw_engine.h"

#include <cmath>
#include <condition_variable>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <mutex>
#include <string>
#include <thread>
#include <utility>
#include <vector>

#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#endif

struct DeepCwSession {
    std::string model_path;
    std::string metadata_path;
    std::thread thread;
    std::mutex mu;
    std::condition_variable cv;
    bool stop;
    bool reset_pending;
    bool tuned;
    int real_audio;
    double sample_rate;
    double pitch_hz;
    double target_rate;
    double center_hz;
    uint64_t epoch;
    std::vector<float> queue;
    std::string transcript;
    std::string note;
    int ready;
    DeepCwFront *front;
    void *hwnd;
    unsigned message;
};

namespace {

void notify_session(DeepCwSession *session)
{
#ifdef _WIN32
    void *hwnd = nullptr;
    unsigned message = 0;
    {
        std::lock_guard<std::mutex> lock(session->mu);
        hwnd = session->hwnd;
        message = session->message;
    }
    if (hwnd && message) {
        PostMessageA(static_cast<HWND>(hwnd), message, 0, 0);
    }
#else
    (void)session;
#endif
}

void ensure_front(DeepCwSession *session)
{
    if (session->front || !(session->target_rate > 0.0) || !(session->sample_rate > 0.0) ||
        !session->tuned) {
        return;
    }
    session->front = deepcw_front_create(session->sample_rate, session->pitch_hz, session->real_audio,
                                         session->target_rate, session->center_hz);
}

void copy_out(const std::string &src, char *buf, int cap)
{
    if (!buf || cap <= 0) {
        return;
    }
    if (src.empty()) {
        buf[0] = '\0';
        return;
    }
    const size_t limit = static_cast<size_t>(cap - 1);
    const size_t start = src.size() > limit ? src.size() - limit : 0;
    const size_t n = src.size() - start;
    std::memcpy(buf, src.data() + start, n);
    buf[n] = '\0';
}

void session_main(DeepCwSession *session)
{
    std::string error;
    DeepCwDecoder *decoder = deepcw_decoder_create(session->model_path.c_str(),
                                                   session->metadata_path.c_str(), &error);
    if (!decoder) {
        {
            std::lock_guard<std::mutex> lock(session->mu);
            session->note = error.empty() ? std::string("DeepCW model did not load") : error;
            session->ready = -1;
        }
        notify_session(session);
        return;
    }
    {
        std::lock_guard<std::mutex> lock(session->mu);
        session->note.clear();
        session->ready = 1;
        ensure_front(session);
    }
    notify_session(session);

    while (true) {
        std::vector<float> chunk;
        bool stop = false;
        bool reset = false;
        uint64_t seen = 0;
        {
            std::unique_lock<std::mutex> lock(session->mu);
            session->cv.wait(lock, [session]() {
                return session->stop || session->reset_pending || !session->queue.empty();
            });
            stop = session->stop;
            reset = session->reset_pending;
            session->reset_pending = false;
            seen = session->epoch;
            chunk.swap(session->queue);
        }
        if (stop) {
            break;
        }
        if (reset) {
            deepcw_decoder_reset(decoder);
        }
        if (chunk.empty()) {
            continue;
        }
        std::string piece;
        deepcw_decoder_process(decoder, chunk.data(), static_cast<int>(chunk.size()), &piece);
        const std::string err = deepcw_decoder_error(decoder);
        bool changed = false;
        {
            std::lock_guard<std::mutex> lock(session->mu);
            if (session->epoch == seen && !piece.empty()) {
                session->transcript = deepcw_decoder_text(decoder);
                changed = true;
            }
            if (session->epoch == seen && !err.empty() && err != session->note) {
                session->note = err;
                changed = true;
            }
        }
        if (changed) {
            notify_session(session);
        }
    }
    deepcw_decoder_destroy(decoder);
}

}  // namespace

DeepCwSession *deepcw_session_create(const char *model_path, const char *metadata_path)
{
    DeepCwSession *session = new DeepCwSession();
    session->stop = false;
    session->reset_pending = false;
    session->tuned = false;
    session->real_audio = 0;
    session->sample_rate = 0.0;
    session->pitch_hz = 0.0;
    session->target_rate = 0.0;
    session->center_hz = 800.0;
    session->epoch = 1;
    session->ready = 0;
    session->front = nullptr;
    session->hwnd = nullptr;
    session->message = 0;

    if (!model_path || !model_path[0] || !metadata_path || !metadata_path[0]) {
        session->note = "DeepCW model not found (models/model.onnx)";
        session->ready = -1;
        return session;
    }

    std::string error;
    double rate = 0.0;
    double center = 0.0;
    if (!deepcw_metadata_audio(metadata_path, &rate, &center, &error)) {
        session->note = error.empty() ? std::string("DeepCW model not found (models/model.onnx)")
                                      : error;
        session->ready = -1;
        return session;
    }

    session->model_path = model_path;
    session->metadata_path = metadata_path;
    session->target_rate = rate;
    session->center_hz = center;
    session->note = "loading model";
    session->thread = std::thread(session_main, session);
    return session;
}

void deepcw_session_destroy(DeepCwSession *session)
{
    if (!session) {
        return;
    }
    {
        std::lock_guard<std::mutex> lock(session->mu);
        session->stop = true;
    }
    session->cv.notify_all();
    if (session->thread.joinable()) {
        session->thread.join();
    }
    deepcw_front_destroy(session->front);
    delete session;
}

void deepcw_session_set_notify(DeepCwSession *session, void *window, unsigned message)
{
    if (!session) {
        return;
    }
    {
        std::lock_guard<std::mutex> lock(session->mu);
        session->hwnd = window;
        session->message = message;
    }
}

int deepcw_session_ready(DeepCwSession *session)
{
    if (!session) {
        return -1;
    }
    std::lock_guard<std::mutex> lock(session->mu);
    return session->ready;
}

void deepcw_session_note(DeepCwSession *session, char *buf, int cap)
{
    if (!buf || cap <= 0) {
        return;
    }
    buf[0] = '\0';
    if (!session) {
        return;
    }
    std::lock_guard<std::mutex> lock(session->mu);
    copy_out(session->note, buf, cap);
}

void deepcw_session_tune(DeepCwSession *session, double sample_rate, double pitch_hz, int real_audio)
{
    if (!session || !(sample_rate >= 100.0) || !std::isfinite(pitch_hz)) {
        return;
    }
    bool changed = false;
    {
        std::lock_guard<std::mutex> lock(session->mu);
        const int audio = real_audio ? 1 : 0;
        /* Thetis CW pitch is an integer hertz. A one-hertz change retunes. */
        changed = !session->tuned || std::fabs(sample_rate - session->sample_rate) > 0.5 ||
                  std::fabs(pitch_hz - session->pitch_hz) > 0.5 || audio != session->real_audio;
        session->sample_rate = sample_rate;
        session->pitch_hz = pitch_hz;
        session->real_audio = audio;
        session->tuned = true;
        ensure_front(session);
        if (changed && session->front) {
            deepcw_front_reset(session->front, session->sample_rate, session->pitch_hz,
                               session->real_audio);
            session->queue.clear();
            session->transcript.clear();
            session->epoch += 1;
            session->reset_pending = true;
        }
    }
    if (changed) {
        session->cv.notify_all();
    }
}

void deepcw_session_clear(DeepCwSession *session)
{
    if (!session) {
        return;
    }
    {
        std::lock_guard<std::mutex> lock(session->mu);
        if (session->front) {
            deepcw_front_reset(session->front, session->sample_rate, session->pitch_hz,
                               session->real_audio);
        }
        session->queue.clear();
        session->transcript.clear();
        session->epoch += 1;
        session->reset_pending = true;
    }
    session->cv.notify_all();
}

void deepcw_session_feed(DeepCwSession *session, const float *interleaved, int complex_count)
{
    if (!session || !interleaved || complex_count <= 0) {
        return;
    }
    bool queued = false;
    {
        std::lock_guard<std::mutex> lock(session->mu);
        if (session->stop || !session->tuned || !session->front) {
            return;
        }
        std::vector<float> pcm;
        deepcw_front_process(session->front, interleaved, complex_count, &pcm);
        if (pcm.empty()) {
            return;
        }
        session->queue.insert(session->queue.end(), pcm.begin(), pcm.end());
        const size_t cap = static_cast<size_t>(session->target_rate * 20.0);
        if (cap > 0 && session->queue.size() > cap) {
            const size_t extra = session->queue.size() - cap;
            session->queue.erase(session->queue.begin(),
                                 session->queue.begin() + static_cast<std::ptrdiff_t>(extra));
        }
        queued = true;
    }
    if (queued) {
        session->cv.notify_all();
    }
}

void deepcw_session_text(DeepCwSession *session, char *buf, int cap)
{
    if (!buf || cap <= 0) {
        return;
    }
    buf[0] = '\0';
    if (!session) {
        return;
    }
    std::lock_guard<std::mutex> lock(session->mu);
    copy_out(session->transcript, buf, cap);
}
