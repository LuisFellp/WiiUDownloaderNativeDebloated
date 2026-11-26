// Command backend exposes the download library to the WinUI front end as a
// line-delimited JSON protocol over stdin/stdout. It exits when stdin closes.
package main

import (
	"bufio"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"

	wiiudownloader "github.com/Xpl0itU/WiiUDownloader"
)

type request struct {
	ID     int             `json:"id"`
	Method string          `json:"method"`
	Params json.RawMessage `json:"params"`
}

var (
	outMutex sync.Mutex
	out      = json.NewEncoder(os.Stdout)

	runMutex sync.Mutex
	current  *run

	treeMutex sync.Mutex
	trees     = map[int]*wiiudownloader.TitleFileTree{}
	nextTree  int

	client = buildHTTPClient()
)

func send(message any) {
	outMutex.Lock()
	defer outMutex.Unlock()
	if err := out.Encode(message); err != nil {
		log.Printf("write failed: %v", err)
	}
}

type titleDTO struct {
	TID    string `json:"tid"`
	Name   string `json:"name"`
	Region uint8  `json:"region"`
	Kind   string `json:"kind"`
	Cat    uint8  `json:"category"`
}

type queueItem struct {
	TID     string `json:"tid"`
	Name    string `json:"name"`
	Version int    `json:"version"`
}

type runError struct {
	Title     string `json:"title"`
	TID       string `json:"tid"`
	Version   int    `json:"version"`
	ErrorType string `json:"errorType"`
	Error     string `json:"error"`
}

type runResult struct {
	Errors    []runError `json:"errors"`
	Cancelled bool       `json:"cancelled"`
}

func main() {
	log.SetOutput(os.Stderr)

	scanner := bufio.NewScanner(os.Stdin)
	scanner.Buffer(make([]byte, 64<<10), 16<<20)
	for scanner.Scan() {
		var req request
		if err := json.Unmarshal(scanner.Bytes(), &req); err != nil {
			log.Printf("bad request: %v", err)
			continue
		}
		// pause and cancel must not queue behind the run they control.
		go handle(req)
	}

	treeMutex.Lock()
	defer treeMutex.Unlock()
	for _, tree := range trees {
		tree.Close()
	}
}

func handle(req request) {
	result, err := dispatch(req)
	if err != nil {
		send(map[string]any{"id": req.ID, "error": err.Error()})
		return
	}
	send(map[string]any{"id": req.ID, "result": result})
}

func dispatch(req request) (result any, err error) {
	defer func() {
		if r := recover(); r != nil {
			err = fmt.Errorf("internal error: %v", r)
		}
	}()

	var p struct {
		TID             string      `json:"tid"`
		Version         int         `json:"version"`
		Items           []queueItem `json:"items"`
		Path            string      `json:"path"`
		Paths           []string    `json:"paths"`
		OutputPath      string      `json:"outputPath"`
		Decrypt         bool        `json:"decrypt"`
		Delete          bool        `json:"delete"`
		ContinueOnError bool        `json:"continueOnError"`
		Handle          int         `json:"handle"`
	}
	if len(req.Params) > 0 {
		if err := json.Unmarshal(req.Params, &p); err != nil {
			return nil, err
		}
	}

	switch req.Method {
	case "titles":
		entries := wiiudownloader.GetTitleEntries(wiiudownloader.TITLE_CATEGORY_ALL)
		titles := make([]titleDTO, 0, len(entries))
		for _, e := range entries {
			titles = append(titles, titleDTO{
				TID:    fmt.Sprintf("%016x", e.TitleID),
				Name:   e.Name,
				Region: e.Region,
				Kind:   wiiudownloader.GetFormattedKind(e.TitleID),
				Cat:    e.Category,
			})
		}
		return titles, nil

	case "size":
		tid, err := parseTID(p.TID)
		if err != nil {
			return nil, err
		}
		return wiiudownloader.FetchTMDSize(tid, p.Version, client)

	case "pause", "cancel":
		runMutex.Lock()
		r := current
		runMutex.Unlock()
		if r == nil {
			return false, nil
		}
		if req.Method == "cancel" {
			r.SetCancelled()
			return false, nil
		}
		return r.togglePaused(), nil

	case "download":
		return withRun(func(r *run) (any, error) {
			return download(r, p.Items, p.Path, p.OutputPath, p.Decrypt, p.Delete, p.ContinueOnError), nil
		})

	case "decrypt":
		return withRun(func(r *run) (any, error) {
			return decrypt(r, p.Paths, p.OutputPath), nil
		})

	case "fakeTicket":
		return withRun(func(r *run) (any, error) {
			return true, fakeTicket(r, p.Path)
		})

	case "listFiles":
		tid, err := parseTID(p.TID)
		if err != nil {
			return nil, err
		}
		tree, err := wiiudownloader.FetchTitleFileTree(tid, p.Version, client)
		if err != nil {
			return nil, err
		}
		treeMutex.Lock()
		defer treeMutex.Unlock()
		nextTree++
		trees[nextTree] = tree
		type fileDTO struct {
			Path   string `json:"path"`
			Size   uint64 `json:"size"`
			Shared bool   `json:"shared"`
		}
		files := make([]fileDTO, 0, len(tree.Files))
		for _, f := range tree.Files {
			files = append(files, fileDTO{f.Path, f.Size, f.Shared})
		}
		return map[string]any{"handle": nextTree, "files": files}, nil

	case "downloadFiles":
		treeMutex.Lock()
		tree := trees[p.Handle]
		treeMutex.Unlock()
		if tree == nil {
			return nil, errors.New("file list is no longer open")
		}
		return withRun(func(r *run) (any, error) {
			r.SetGameTitle(tree.Name)
			if err := tree.DownloadFiles(p.Path, p.Paths, r); err != nil && !r.Cancelled() {
				return nil, err
			}
			return runResult{Errors: []runError{}, Cancelled: r.Cancelled()}, nil
		})

	case "closeFiles":
		treeMutex.Lock()
		defer treeMutex.Unlock()
		if tree := trees[p.Handle]; tree != nil {
			delete(trees, p.Handle)
			return true, tree.Close()
		}
		return false, nil
	}
	return nil, fmt.Errorf("unknown method %q", req.Method)
}

// withRun allows a single transfer at a time, which pause and cancel act on.
func withRun(f func(*run) (any, error)) (any, error) {
	runMutex.Lock()
	if current != nil {
		runMutex.Unlock()
		return nil, errors.New("another operation is already running")
	}
	r := newRun()
	current = r
	runMutex.Unlock()

	defer func() {
		runMutex.Lock()
		current = nil
		runMutex.Unlock()
	}()
	return f(r)
}

func parseTID(s string) (uint64, error) {
	if len(s) != 16 {
		return 0, fmt.Errorf("invalid Title ID length: expected 16 characters, got %d", len(s))
	}
	return strconv.ParseUint(s, 16, 64)
}

func download(r *run, items []queueItem, path, decryptOutput string, doDecrypt, deleteEncrypted, continueOnError bool) runResult {
	result := runResult{Errors: []runError{}}
	for i, item := range items {
		if r.Cancelled() {
			break
		}
		tid, err := parseTID(item.TID)
		if err == nil {
			send(map[string]any{"event": "title", "tid": item.TID, "state": "downloading", "index": i, "total": len(items)})
			titlePath := filepath.Join(path, fmt.Sprintf("%s [%s] [%016x]", normalizeFilename(item.Name), wiiudownloader.GetFormattedKind(tid), tid))
			if item.Version >= 0 {
				titlePath = fmt.Sprintf("%s [v%d]", titlePath, item.Version)
			}
			err = wiiudownloader.DownloadTitle(fmt.Sprintf("%016x", tid), titlePath, item.Version, doDecrypt, r, deleteEncrypted, client, decryptOutput)
		}

		state := "done"
		switch {
		case r.Cancelled():
			state = "cancelled"
		case err != nil:
			state = "failed"
			result.Errors = append(result.Errors, runError{item.Name, item.TID, item.Version, detectErrorType(err.Error()), err.Error()})
		}
		// A failed title stays queued only when the run stops on it.
		remove := state == "done" || (state == "failed" && continueOnError)
		send(map[string]any{"event": "title", "tid": item.TID, "state": state, "index": i, "total": len(items), "remove": remove})
		if r.Cancelled() || (err != nil && !continueOnError) {
			break
		}
	}
	result.Cancelled = r.Cancelled()
	return result
}

// decrypt skips a failing folder so the batch continues.
func decrypt(r *run, paths []string, outputPath string) runResult {
	result := runResult{Errors: []runError{}}
	for _, path := range paths {
		if r.Cancelled() {
			break
		}
		r.ResetTotals()
		r.SetGameTitle(filepath.Base(path))
		target := ""
		if outputPath != "" {
			target = filepath.Join(outputPath, filepath.Base(path))
		}
		if err := wiiudownloader.DecryptContents(path, r, false, target); err != nil {
			result.Errors = append(result.Errors, runError{Title: filepath.Base(path), ErrorType: "Decryption", Error: err.Error()})
		}
	}
	result.Cancelled = r.Cancelled()
	return result
}

func fakeTicket(r *run, tmdPath string) error {
	file, err := os.Open(tmdPath)
	if err != nil {
		return err
	}
	defer file.Close()
	data, err := io.ReadAll(io.LimitReader(file, 16<<20))
	if err != nil {
		return err
	}
	tmd, err := wiiudownloader.ParseTMD(data)
	if err != nil {
		return err
	}
	keyType := uint8(wiiudownloader.TITLE_KEY_mypass)
	if entry := wiiudownloader.GetTitleEntryFromTid(tmd.TitleID); entry.TitleID == tmd.TitleID {
		keyType = entry.Key
	}
	key, err := wiiudownloader.GenerateKeyWithType(fmt.Sprintf("%016x", tmd.TitleID), keyType)
	if err != nil {
		return err
	}
	dir := filepath.Dir(tmdPath)
	if err := wiiudownloader.GenerateTicket(filepath.Join(dir, "title.tik"), tmd.TitleID, key, tmd.TitleVersion); err != nil {
		return err
	}
	return wiiudownloader.GenerateCert(tmd, filepath.Join(dir, "title.cert"), r, client)
}

func normalizeFilename(filename string) string {
	var b strings.Builder
	shouldAppend := true
	firstChar := true
	for _, c := range filename {
		switch {
		case c == '_':
			if shouldAppend {
				b.WriteRune('_')
				shouldAppend = false
			}
			firstChar = false
		case c == ' ':
			if shouldAppend && !firstChar {
				b.WriteRune(' ')
				shouldAppend = false
			}
		case (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'):
			b.WriteRune(c)
			shouldAppend = true
			firstChar = false
		}
	}
	return strings.TrimSuffix(b.String(), "_")
}

func detectErrorType(message string) string {
	lower := strings.ToLower(message)
	has := func(parts ...string) bool {
		for _, part := range parts {
			if strings.Contains(lower, part) {
				return true
			}
		}
		return false
	}
	switch {
	case has("tmd"):
		return "TMD Download"
	case has("tik", "cetk"):
		return "Ticket Download"
	case has("cert"):
		return "Certificate Download"
	case has("decrypt"):
		return "Decryption"
	case has(".app", ".h3"):
		return "Content Download"
	case has("content not found"):
		return "Decryption"
	case has("status code", "connection", "timeout", "network"):
		return "Network Error"
	case has("permission", "no such file"):
		return "File I/O Error"
	}
	return "Download Error"
}
