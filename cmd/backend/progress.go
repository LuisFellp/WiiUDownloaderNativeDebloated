package main

import (
	"sync"
	"time"
)

const (
	maxSpeeds      = 32
	smoothing      = 0.2
	reportInterval = 100 * time.Millisecond
)

// run implements wiiudownloader.ProgressReporter by emitting events.
type run struct {
	mutex sync.Mutex
	cond  *sync.Cond

	paused     bool
	cancelled  bool
	done       chan struct{}
	cancelOnce sync.Once

	title      string
	toDownload int64
	downloaded int64
	perFile    map[string]int64

	speeds     []float64
	lastBytes  int64
	lastSample time.Time
	lastReport time.Time
}

func newRun() *run {
	r := &run{done: make(chan struct{}), perFile: map[string]int64{}}
	r.cond = sync.NewCond(&r.mutex)
	return r
}

func (r *run) SetGameTitle(title string) {
	r.mutex.Lock()
	r.title = title
	r.mutex.Unlock()
	send(map[string]any{"event": "progress", "phase": "preparing", "title": title, "fraction": 0.0})
}

func (r *run) UpdateDownloadProgress(downloaded int64, filename string) {
	r.mutex.Lock()
	if _, known := r.perFile[filename]; !known || downloaded == 0 {
		r.mutex.Unlock()
		return
	}
	r.perFile[filename] += downloaded

	now := time.Now()
	if now.Sub(r.lastReport) < reportInterval {
		r.mutex.Unlock()
		return
	}
	r.lastReport = now

	total := r.downloaded
	for _, v := range r.perFile {
		total += v
	}
	speed := r.sample(total, now)
	toDownload, title := r.toDownload, r.title
	r.mutex.Unlock()

	fraction := 0.0
	if toDownload > 0 {
		fraction = min(float64(total)/float64(toDownload), 1)
	}
	send(map[string]any{"event": "progress", "phase": "downloading", "title": title, "fraction": fraction, "done": total, "total": toDownload, "speed": speed})
}

// sample returns a smoothed transfer rate. Callers hold r.mutex.
func (r *run) sample(total int64, now time.Time) float64 {
	if !r.lastSample.IsZero() {
		elapsed := now.Sub(r.lastSample)
		if elapsed >= reportInterval {
			r.speeds = append(r.speeds, max(float64(total-r.lastBytes)/elapsed.Seconds(), 0))
			if len(r.speeds) > maxSpeeds {
				r.speeds = r.speeds[len(r.speeds)-maxSpeeds:]
			}
		}
	}
	r.lastBytes, r.lastSample = total, now
	if len(r.speeds) == 0 {
		return 0
	}
	var sum float64
	for _, s := range r.speeds {
		sum += s
	}
	return smoothing*r.speeds[len(r.speeds)-1] + (1-smoothing)*sum/float64(len(r.speeds))
}

func (r *run) UpdateDecryptionProgress(progress float64) {
	r.mutex.Lock()
	now := time.Now()
	if progress < 1 && now.Sub(r.lastReport) < reportInterval {
		r.mutex.Unlock()
		return
	}
	r.lastReport = now
	title := r.title
	r.mutex.Unlock()
	send(map[string]any{"event": "progress", "phase": "decrypting", "title": title, "fraction": progress})
}

func (r *run) Cancelled() bool {
	r.mutex.Lock()
	defer r.mutex.Unlock()
	return r.cancelled
}

func (r *run) SetCancelled() {
	r.mutex.Lock()
	r.cancelled = true
	r.paused = false
	r.cond.Broadcast()
	r.mutex.Unlock()
	r.cancelOnce.Do(func() { close(r.done) })
}

func (r *run) Done() <-chan struct{} { return r.done }

func (r *run) WaitIfPaused() bool {
	r.mutex.Lock()
	defer r.mutex.Unlock()
	for r.paused && !r.cancelled {
		r.cond.Wait()
	}
	return !r.cancelled
}

func (r *run) togglePaused() bool {
	r.mutex.Lock()
	defer r.mutex.Unlock()
	if !r.cancelled {
		r.paused = !r.paused
		r.cond.Broadcast()
	}
	return r.paused
}

func (r *run) SetDownloadSize(size int64) {
	r.mutex.Lock()
	defer r.mutex.Unlock()
	r.toDownload = size
}

func (r *run) ResetTotals() {
	r.mutex.Lock()
	defer r.mutex.Unlock()
	r.perFile = map[string]int64{}
	r.downloaded, r.toDownload, r.lastBytes = 0, 0, 0
	r.speeds = nil
	r.lastSample = time.Time{}
}

func (r *run) MarkFileAsDone(filename string) {
	r.mutex.Lock()
	defer r.mutex.Unlock()
	r.downloaded += r.perFile[filename]
	delete(r.perFile, filename)
}

func (r *run) SetTotalDownloadedForFile(filename string, downloaded int64) {
	r.mutex.Lock()
	defer r.mutex.Unlock()
	r.perFile[filename] = downloaded
}

func (r *run) SetStartTime(time.Time) {}
