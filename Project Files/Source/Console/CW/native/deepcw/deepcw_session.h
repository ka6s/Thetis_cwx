#ifndef DEEPCW_SESSION_H
#define DEEPCW_SESSION_H

/*
 * One DeepCW decoder for the Win32 Morse pane.
 *
 * The model loads on a background thread. feed() turns radio samples into
 * 3200 Hz audio and queues them. text() is the transcript since the last
 * clear. The window keeps its own adopted prefix.
 */

#ifdef __cplusplus
extern "C" {
#endif

typedef struct DeepCwSession DeepCwSession;

/* model_path or metadata_path may be null when the files were not found. */
DeepCwSession *deepcw_session_create(const char *model_path, const char *metadata_path);
void deepcw_session_destroy(DeepCwSession *session);

/* Post `message` to `window` when the transcript or the status note changes. */
void deepcw_session_set_notify(DeepCwSession *session, void *window, unsigned message);

/* Empty when the model is ready. Otherwise "loading model" or the error. */
void deepcw_session_note(DeepCwSession *session, char *buf, int cap);

/* 1 when the model can decode, 0 while it loads, -1 on failure. */
int deepcw_session_ready(DeepCwSession *session);

/* real_audio != 0: the chunk is receiver audio. pitch_hz is the true tone. */
void deepcw_session_tune(DeepCwSession *session, double sample_rate, double pitch_hz,
                         int real_audio);

/* Drop the transcript and keep the model. Later audio still decodes. */
void deepcw_session_clear(DeepCwSession *session);

/* interleaved is complex_count IQ pairs. Safe from the radio thread. */
void deepcw_session_feed(DeepCwSession *session, const float *interleaved, int complex_count);

/* The engine transcript, newest characters kept when it does not fit. */
void deepcw_session_text(DeepCwSession *session, char *buf, int cap);

#ifdef __cplusplus
}
#endif

#endif
