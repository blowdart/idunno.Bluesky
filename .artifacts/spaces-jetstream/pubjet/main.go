// Command pubjet stands in for public Jetstream. jetstream-spaces subscribes to
// it only for account lifecycle events; this stub accepts that subscription and
// sends nothing, which is equivalent to a network with no account changes.
package main

import (
	"log"
	"net/http"

	"github.com/coder/websocket"
)

func main() {
	http.HandleFunc("/xrpc/network.bsky.jetstream.subscribeEvents", func(w http.ResponseWriter, r *http.Request) {
		conn, err := websocket.Accept(w, r, &websocket.AcceptOptions{Subprotocols: []string{"xrpc.v1.json"}})
		if err != nil {
			log.Printf("accept failed: %v", err)
			return
		}
		log.Printf("account subscription connected: %s", r.URL.RawQuery)
		ctx := conn.CloseRead(r.Context())
		<-ctx.Done()
		log.Printf("account subscription closed")
	})
	http.HandleFunc("/", func(w http.ResponseWriter, r *http.Request) {
		log.Printf("not found: %s %s", r.Method, r.URL.Path)
		http.NotFound(w, r)
	})
	log.Fatal(http.ListenAndServe("127.0.0.1:6008", nil))
}
