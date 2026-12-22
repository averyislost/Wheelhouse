CREATE TABLE genius_config (id INTEGER NOT NULL PRIMARY KEY, version INTEGER UNIQUE,
 default_num_results INTEGER DEFAULT 0, min_num_results INTEGER DEFAULT 0, data BLOB);
CREATE TABLE genius_metadata (genius_id INTEGER NOT NULL PRIMARY KEY, version INTEGER, data BLOB);
CREATE TABLE genius_similarities (genius_id INTEGER NOT NULL PRIMARY KEY, version INTEGER, data BLOB);
