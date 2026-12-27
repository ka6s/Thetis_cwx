/**
 * Mono-audio face of the DeepCW session for Thetis.
 * The CWX audio tap is real receiver audio, one sample per frame.
 */

#include "deepcw_api.h"

#include "deepcw_session.h"

#include <cstring>
#include <string>
#include <vector>

struct DeepCwApi {
    DeepCwSession *session;
    std::vector<float> interleaved;
};

namespace {

void copy_note(DeepCwSession *session, char *note, int note_cap)
{
    if (!note || note_cap <= 0) {
        return;
    }
    note[0] = '\0';
    if (session) {
        deepcw_session_note(session, note, note_cap);
    }
}

}  // namespace

DeepCwApi *deepcw_api_create(const char *model_path, const char *metadata_path)
{
    DeepCwApi *api = new DeepCwApi();
    api->session = deepcw_session_create(model_path, metadata_path);
    return api;
}

void deepcw_api_destroy(DeepCwApi *api)
{
    if (!api) {
        return;
    }
    deepcw_session_destroy(api->session);
    delete api;
}

int deepcw_api_status(DeepCwApi *api, char *note, int note_cap)
{
    if (!api || !api->session) {
        copy_note(nullptr, note, note_cap);
        return -1;
    }
    copy_note(api->session, note, note_cap);
    return deepcw_session_ready(api->session);
}

void deepcw_api_tune(DeepCwApi *api, double sample_rate, double pitch_hz)
{
    if (!api || !api->session) {
        return;
    }
    deepcw_session_tune(api->session, sample_rate, pitch_hz, 1);
}

void deepcw_api_reset(DeepCwApi *api)
{
    if (!api || !api->session) {
        return;
    }
    deepcw_session_clear(api->session);
}

void deepcw_api_process(DeepCwApi *api, const float *samples, int count)
{
    if (!api || !api->session || !samples || count <= 0) {
        return;
    }
    api->interleaved.resize(static_cast<size_t>(count) * 2);
    for (int i = 0; i < count; ++i) {
        api->interleaved[static_cast<size_t>(i) * 2] = samples[i];
        api->interleaved[static_cast<size_t>(i) * 2 + 1] = 0.0f;
    }
    deepcw_session_feed(api->session, api->interleaved.data(), count);
}

int deepcw_api_text(DeepCwApi *api, char *buf, int cap)
{
    if (!buf || cap <= 0) {
        return 0;
    }
    buf[0] = '\0';
    if (!api || !api->session) {
        return 0;
    }
    deepcw_session_text(api->session, buf, cap);
    return static_cast<int>(std::strlen(buf));
}
