# Local PLC directory and Spaces-capable reference PDS from the atproto dev-env.
FROM node:26-bookworm

ARG ATPROTO_COMMIT=83c6d6cf4d458fd9154f98f46eb08ecb2514d65d
RUN npm install --global pnpm@12.16.1

WORKDIR /atproto
RUN git init -q \
 && git remote add origin https://github.com/bluesky-social/atproto.git \
 && git fetch -q --depth 1 origin ${ATPROTO_COMMIT} \
 && git checkout -q FETCH_HEAD

RUN pnpm install --frozen-lockfile
RUN pnpm --filter "@atproto/dev-env..." run build

COPY devnet.mjs /atproto/packages/dev-env/devnet.mjs
WORKDIR /atproto/packages/dev-env
CMD ["node", "devnet.mjs"]
